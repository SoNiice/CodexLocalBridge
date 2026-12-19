using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Host.Inspection;
using CodexLocalBridge.Host.Management;
using CodexLocalBridge.Host.Persistence;
using CodexLocalBridge.Host.Security;
using CodexLocalBridge.Management.Integration;

namespace CodexLocalBridge.Host.Dashboard;

internal static class ManagementEndpoints
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void MapManagementEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard/integration", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () => Results.Json(await integration.StatusAsync(context.RequestAborted))));
        app.MapGet("/api/dashboard/discover", (HttpContext context, DashboardSession session, ModelDiscovery discovery) => GuardAsync(context, session, async () => Results.Json(await discovery.ReadAsync(context.RequestAborted))));
        app.MapPost("/api/dashboard/model/save", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            var registration = await ReadAsync<ModelRegistration>(context);
            await integration.SaveModelAsync(registration, context.RequestAborted);
            return Success("Model saved. Reopen Codex to refresh its picker.");
        }));
        app.MapPost("/api/dashboard/model/remove", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<ModelIdRequest>(context);
            await integration.RemoveModelAsync(request.Id, context.RequestAborted);
            return Success("Model registration removed. llama-swap files were not changed.");
        }));
        app.MapPost("/api/dashboard/integration/install", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            await integration.InstallAsync(context.RequestAborted);
            return Success("Codex integration installed or repaired. Reopen Codex.");
        }));
        app.MapPost("/api/dashboard/integration/undo", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            await integration.UndoAsync(context.RequestAborted);
            return Success("Managed Codex configuration removed. Catalog and backups retained.");
        }));
        app.MapPost("/api/dashboard/integration/seal", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            await integration.SealAsync(context.RequestAborted);
            return Success("Catalog checksum verified and recorded.");
        }));
        app.MapPost("/api/dashboard/integration/restore", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            await integration.RestoreAsync(context.RequestAborted);
            return Success("Previous catalog restored. Other Codex settings were not overwritten.");
        }));
        app.MapPost("/api/dashboard/integration/test", (HttpContext context, DashboardSession session, CodexIntegrationService integration) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<SmokeTestRequest>(context);
            var code = await integration.SmokeTestAsync(request.Id, request.AllowCloud, context.RequestAborted);
            return Results.Json(new
            {
                passed = code == 0,
                message = code == 0 ? "Native Codex CLI smoke test exited successfully." : $"Codex CLI exited with code {code}."
            });
        }));

        app.MapGet("/api/dashboard/capture", (HttpContext context, DashboardSession session, TrafficCaptureStore captures) => GuardAsync(context, session, () =>
        {
            var id = context.Request.Query["id"].ToString();
            var capture = id.Length == 32 && id.All(Uri.IsHexDigit) ? captures.Get(id) : null;
            return Task.FromResult<IResult>(capture is null ? Results.NotFound(new
            {
                error = "No body capture retained for this request. Enable capture before sending a new request."
            }) : Results.Json(capture));
        }));
        app.MapPost("/api/dashboard/capture/settings", (HttpContext context, DashboardSession session, TrafficCaptureStore captures) => GuardAsync(context, session, async () =>
        {
            captures.Update(await ReadAsync<CaptureSettings>(context));
            return Results.Json(captures.Settings);
        }));
        app.MapPost("/api/dashboard/capture/clear", (HttpContext context, DashboardSession session, TrafficCaptureStore captures) => GuardAsync(context, session, () =>
        {
            captures.Clear();
            return Task.FromResult(Success("Captured bodies cleared."));
        }));
        app.MapPost("/api/dashboard/history/clear", (HttpContext context, DashboardSession session, TrafficCaptureStore captures, RequestHistoryStore history, BridgeStatistics statistics) => GuardAsync(context, session, () =>
        {
            history.Clear();
            statistics.ClearRecent();
            captures.Clear();
            return Task.FromResult(Success("Request history and captured bodies cleared. Active requests and session counters are unchanged."));
        }));
        app.MapGet("/api/dashboard/logs", (HttpContext context, DashboardSession session) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(new { text = BridgeFileLogger.ReadRecent() }))));
    }

    private static IResult Success(string message) => Results.Json(new { message });

    private static async Task<T> ReadAsync<T>(HttpContext context) where T : class
    {
        if (!context.Request.HasJsonContentType())
            throw new ArgumentException("Expected application/json.");
        var body = await RequestBuffer.ReadAsync(context.Request.Body, context.Request.ContentLength, 32768, context.RequestAborted);
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().GroupBy(property => property.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new ArgumentException("Expected a JSON object without duplicate properties.");
        return document.RootElement.Deserialize<T>(_json) ?? throw new JsonException("Missing request body.");
    }

    private static async Task<IResult> GuardAsync(HttpContext context, DashboardSession session, Func<Task<IResult>> action)
    {
        if (!session.Authorizes(context.Request))
            return Results.StatusCode(403);
        try
        {
            return await action();
        }
        catch (RequestTooLargeException)
        {
            return Results.StatusCode(413);
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            return Results.Json(new
            {
                error = "Management operation timed out."
            }, statusCode: 504);
        }
        catch (OperationCanceledException)
        {
            return Results.StatusCode(499);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            return Results.BadRequest(new
            {
                error = exception.Message
            });
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or HttpRequestException or Win32Exception)
        {
            return Results.Json(new
            {
                error = "Management operation failed (" + exception.GetType().Name + "). Check llama-swap availability, file permissions and Codex state."
            }, statusCode: 502);
        }
    }

    private sealed record ModelIdRequest(string Id);
    private sealed record SmokeTestRequest(string Id, bool AllowCloud);
}

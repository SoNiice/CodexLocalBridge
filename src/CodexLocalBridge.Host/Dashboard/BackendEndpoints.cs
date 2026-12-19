using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Security;
using CodexLocalBridge.Management.Backend;

namespace CodexLocalBridge.Host.Dashboard;

internal static class BackendEndpoints
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void MapBackendEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard/backend/status", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(backend.Status()))));
        app.MapGet("/api/dashboard/backend/config", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(backend.Read()))));
        app.MapPost("/api/dashboard/backend/config/inspect", (HttpContext context, DashboardSession session) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<InspectRequest>(context);
            return Results.Json(BackendYamlEditor.Inspect(request.Text));
        }));
        app.MapPost("/api/dashboard/backend/config/draft", (HttpContext context, DashboardSession session) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<DraftRequest>(context);
            var text = BackendYamlEditor.Apply(request.Text, request.Edit);
            return Results.Json(new
            {
                text,
                view = BackendYamlEditor.Inspect(text)
            });
        }));
        app.MapPost("/api/dashboard/backend/config/save", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<SaveRequest>(context);
            return Results.Json(backend.Save(request.Text, request.Revision));
        }));
        app.MapGet("/api/dashboard/backend/config/backups", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(backend.Backups()))));
        app.MapPost("/api/dashboard/backend/config/backup", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<BackupRequest>(context);
            return Results.Json(new
            {
                text = backend.ReadBackup(request.Id)
            });
        }));
        app.MapPost("/api/dashboard/backend/config/help-path", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<HelpPathRequest>(context);
            return Results.Json(new
            {
                executable = backend.HelpExecutable(request.Model)
            });
        }));
        app.MapPost("/api/dashboard/backend/config/help", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<HelpRequest>(context);
            return Results.Json(await backend.ReadHelpAsync(request.Model, request.Executable, request.Refresh, context.RequestAborted));
        }));
        app.MapGet("/api/dashboard/backend/config/retention", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(new { retention = backend.Retention() }))));
        app.MapPost("/api/dashboard/backend/config/retention", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, async () => Results.Json(new { retention = backend.SetRetention((await ReadAsync<RetentionRequest>(context)).Count) })));
        app.MapGet("/api/dashboard/backend/runtime", (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(backend.ReadRuntimeAsync(context.RequestAborted)))));
        app.MapPost("/api/dashboard/backend/benchmark", (HttpContext context, DashboardSession session, BackendBenchmark benchmark) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<HelpPathRequest>(context);
            return Results.Json(await benchmark.RunAsync(request.Model, context.RequestAborted));
        }));
        app.MapGet("/api/dashboard/backend/presets", (HttpContext context, DashboardSession session, BackendPresetStore presets) => GuardAsync(context, session, () => Task.FromResult<IResult>(Results.Json(presets.List()))));
        app.MapPost("/api/dashboard/backend/preset/save", (HttpContext context, DashboardSession session, BackendPresetStore presets) => GuardAsync(context, session, async () => Results.Json(presets.Save(await ReadAsync<LlamaPreset>(context)))));
        app.MapPost("/api/dashboard/backend/preset/remove", (HttpContext context, DashboardSession session, BackendPresetStore presets) => GuardAsync(context, session, async () =>
        {
            var request = await ReadAsync<PresetRequest>(context);
            return Results.Json(presets.Remove(request.Name));
        }));
        foreach (var action in new[] { "start", "stop", "restart" })
        {
            app.MapPost("/api/dashboard/backend/" + action, (HttpContext context, DashboardSession session, BackendAdministration backend) => GuardAsync(context, session, async () => Results.Json(new { message = await backend.RunAsync(action) })));
        }
    }

    private static async Task<T> ReadAsync<T>(HttpContext context) where T : class
    {
        if (!context.Request.HasJsonContentType())
            throw new ArgumentException("Expected application/json.");
        var bytes = await RequestBuffer.ReadAsync(context.Request.Body, context.Request.ContentLength, 8 * 1024 * 1024, context.RequestAborted);
        using var document = JsonDocument.Parse(bytes);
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
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or Win32Exception)
        {
            return Results.Json(new
            {
                error = "llama-swap management failed (" + exception.GetType().Name + "). Check the selected file, process and permissions."
            }, statusCode: 502);
        }
    }

    private sealed record InspectRequest(string Text);
    private sealed record DraftRequest(string Text, BackendYamlEdit Edit);
    private sealed record SaveRequest(string Text, string Revision);
    private sealed record BackupRequest(string Id);
    private sealed record HelpPathRequest(string Model);
    private sealed record HelpRequest(string Model, string Executable, bool Refresh = false);
    private sealed record RetentionRequest(int Count);
    private sealed record PresetRequest(string Name);
}

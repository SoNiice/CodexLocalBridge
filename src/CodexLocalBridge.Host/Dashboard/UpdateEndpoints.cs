using CodexLocalBridge.Host.Security;
using CodexLocalBridge.Host.Updates;

namespace CodexLocalBridge.Host.Dashboard;

internal static class UpdateEndpoints
{
    public static void MapUpdateEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard/updates", (GitHubUpdateService updates) => Results.Json(updates.Snapshot()));

        app.MapPost("/api/dashboard/updates/check", async (HttpContext context, DashboardSession session, GitHubUpdateService updates) =>
        {
            if (!session.Authorizes(context.Request))
                return Results.StatusCode(403);
            await updates.CheckAsync(context.RequestAborted);
            return Results.Json(updates.Snapshot());
        });

        app.MapPost("/api/dashboard/updates/dismiss", (HttpContext context, DashboardSession session, GitHubUpdateService updates) =>
        {
            if (!session.Authorizes(context.Request))
                return Results.StatusCode(403);
            updates.Dismiss();
            return Results.Json(updates.Snapshot());
        });

        app.MapPost("/api/dashboard/updates/apply", async (HttpContext context, DashboardSession session, GitHubUpdateService updates, BridgeUpdateControl control) =>
        {
            if (!session.Authorizes(context.Request))
                return Results.StatusCode(403);
            try
            {
                var staged = await updates.StageAsync(context.RequestAborted);
                control.RequestApply(staged);
                return Results.Json(new
                {
                    state = "applying"
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or OperationCanceledException or InvalidDataException or IOException)
            {
                return Results.Json(new
                {
                    error = exception.Message
                }, statusCode: 502);
            }
        });
    }
}

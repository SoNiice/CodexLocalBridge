using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;

namespace CodexLocalBridge.Host.Routing;

internal static class BridgeEndpoints
{
    public static void MapBridgeEndpoints(this WebApplication app, BridgeConfiguration configuration)
    {
        app.MapGet("/health", (RuntimeSettingsStore store, CatalogStore catalogs) =>
        {
            var settings = store.Current;
            var catalog = catalogs.Current;
            return Results.Json(new
            {
                ready = true,
                backend = configuration.Backend.AbsoluteUri,
                version = BridgeLimits.Version,
                mode = catalog.Mode,
                localModels = catalog.LocalCount,
                cloudModels = catalog.CloudCount,
                namespaceMode = settings.NamespaceMode,
                toolProfile = settings.ToolProfile,
                catalogChecksum = catalog.Checksum,
                firstByteTimeoutSeconds = settings.FirstByteTimeoutSeconds,
                cloudFirstByteTimeoutSeconds = settings.CloudFirstByteTimeoutSeconds
            });
        });

        app.MapGet("/stats", (RuntimeSettingsStore store, BridgeStatistics statistics) =>
        {
            var settings = store.Current;
            return Results.Json(statistics.Snapshot(settings.NamespaceMode, settings.ToolProfile));
        });

        app.MapGet("/v1/models", (HttpContext context, BridgeForwarder forwarder, RuntimeSettingsStore store) => forwarder.ForwardAsync(context, "models", false, store.Current));
        app.MapPost("/v1/responses", (HttpContext context, BridgeForwarder forwarder, RuntimeSettingsStore store) => forwarder.ForwardAsync(context, "responses", false, store.Current));
        var shared = app.MapGroup("/codex/{route}/v1");
        shared.MapGet("/health", (string route, CatalogStore catalogs, RuntimeSettingsStore store) =>
        {
            var catalog = catalogs.Current;
            if (!catalog.MatchesRoute(route))
                return Results.NotFound();
            var settings = store.Current;
            return Results.Json(new
            {
                ready = true,
                mode = "shared",
                version = BridgeLimits.Version,
                localModels = catalog.LocalCount,
                cloudModels = catalog.CloudCount,
                namespaceMode = settings.NamespaceMode,
                toolProfile = settings.ToolProfile
            });
        });
        shared.MapGet("/models", (string route, CatalogStore catalogs) =>
        {
            var catalog = catalogs.Current;
            return catalog.MatchesRoute(route) ? Results.Bytes(catalog.CatalogBytes!, "application/json") : Results.NotFound();
        });
        shared.MapPost("/responses", (string route, HttpContext context, CatalogStore catalogs, SharedRequestRouter router) => RouteAsync(route, context, catalogs, router, "responses"));
        shared.MapPost("/responses/compact", (string route, HttpContext context, CatalogStore catalogs, SharedRequestRouter router) => RouteAsync(route, context, catalogs, router, "responses/compact"));
    }

    private static Task RouteAsync(string route, HttpContext context, CatalogStore catalogs, SharedRequestRouter router, string endpoint)
    {
        var catalog = catalogs.Current;
        if (catalog.MatchesRoute(route))
            return router.RouteAsync(context, endpoint, catalog);
        context.Response.StatusCode = 404;
        return Task.CompletedTask;
    }
}

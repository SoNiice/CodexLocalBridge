using System.Net;

namespace CodexLocalBridge.Host.Security;

internal static class LoopbackGuard
{
    private static readonly HashSet<string> _dashboardPaths = new(StringComparer.Ordinal)
    {
        "/", "/dashboard.css", "/dashboard.js", "/configuration-studio.js", "/favicon.svg", "/api/dashboard/snapshot", "/api/dashboard/settings", "/api/dashboard/settings/reset",
        "/api/dashboard/probe/native", "/api/dashboard/probe/goals", "/api/dashboard/probe/agents",
        "/api/dashboard/integration", "/api/dashboard/discover", "/api/dashboard/model/save", "/api/dashboard/model/remove",
        "/api/dashboard/integration/install", "/api/dashboard/integration/undo", "/api/dashboard/integration/seal", "/api/dashboard/integration/restore", "/api/dashboard/integration/test",
        "/api/dashboard/backend/status", "/api/dashboard/backend/config", "/api/dashboard/backend/config/inspect", "/api/dashboard/backend/config/draft",
        "/api/dashboard/backend/presets", "/api/dashboard/backend/config/backups", "/api/dashboard/backend/config/backup", "/api/dashboard/backend/config/help-path", "/api/dashboard/backend/config/help", "/api/dashboard/backend/benchmark", "/api/dashboard/backend/preset/save", "/api/dashboard/backend/preset/remove",
        "/api/dashboard/backend/config/save", "/api/dashboard/backend/start", "/api/dashboard/backend/stop", "/api/dashboard/backend/restart",
        "/api/dashboard/capture", "/api/dashboard/capture/settings", "/api/dashboard/capture/clear", "/api/dashboard/history/clear", "/api/dashboard/logs", "/api/dashboard/updates"
    };

    private static readonly HashSet<string> _mutationPaths = new(StringComparer.Ordinal)
    {
        "/api/dashboard/settings", "/api/dashboard/settings/reset", "/api/dashboard/probe/native", "/api/dashboard/probe/goals", "/api/dashboard/probe/agents",
        "/api/dashboard/model/save", "/api/dashboard/model/remove", "/api/dashboard/integration/install", "/api/dashboard/integration/undo",
        "/api/dashboard/integration/seal", "/api/dashboard/integration/restore", "/api/dashboard/integration/test", "/api/dashboard/capture/settings",
        "/api/dashboard/capture/clear", "/api/dashboard/history/clear",
        "/api/dashboard/backend/config/inspect", "/api/dashboard/backend/config/draft", "/api/dashboard/backend/config/save",
        "/api/dashboard/backend/config/backup", "/api/dashboard/backend/config/help-path", "/api/dashboard/backend/config/help", "/api/dashboard/backend/benchmark", "/api/dashboard/backend/preset/save", "/api/dashboard/backend/preset/remove",
        "/api/dashboard/backend/start", "/api/dashboard/backend/stop", "/api/dashboard/backend/restart",
        "/api/dashboard/updates/check", "/api/dashboard/updates/dismiss", "/api/dashboard/updates/apply"
    };

    public static bool IsDashboardPath(string? path) => path is not null && _dashboardPaths.Contains(path);

    public static bool IsAllowed(HttpRequest request, int port)
    {
        if (request.HttpContext.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
            request.Host.Host != "127.0.0.1" || request.Host.Port != port)
            return false;

        var path = request.Path.Value;
        if (!IsDashboardPath(path))
            return !request.Headers.ContainsKey("Origin") && !request.Headers.ContainsKey("Sec-Fetch-Site");

        var expectedOrigin = $"http://127.0.0.1:{port}";
        var origin = request.Headers["Origin"];
        var fetchSite = request.Headers["Sec-Fetch-Site"];
        var hasOrigin = request.Headers.ContainsKey("Origin");
        var hasFetchSite = request.Headers.ContainsKey("Sec-Fetch-Site");

        if (hasOrigin && (origin.Count != 1 || origin[0] != expectedOrigin))
            return false;

        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            if (!hasFetchSite)
                return true;
            if (fetchSite.Count != 1)
                return false;
            if (fetchSite[0] == "same-origin" || (path == "/" && fetchSite[0] == "none"))
                return true;
            // A bridge restart on a new port hands the dashboard over from the old page. Different
            // ports on 127.0.0.1 are same-site but cross-origin, so the navigation arrives as
            // same-site; allow only top-level document requests to the entry page itself.
            var mode = request.Headers["Sec-Fetch-Mode"];
            var destination = request.Headers["Sec-Fetch-Dest"];
            return (fetchSite[0] == "same-site" || fetchSite[0] == "cross-origin") && path == "/" &&
                mode.Count == 1 && mode[0] == "navigate" && destination.Count == 1 && destination[0] == "document";
        }

        return HttpMethods.IsPost(request.Method) && path is not null && _mutationPaths.Contains(path) &&
            hasOrigin && hasFetchSite && fetchSite.Count == 1 && fetchSite[0] == "same-origin";
    }
}

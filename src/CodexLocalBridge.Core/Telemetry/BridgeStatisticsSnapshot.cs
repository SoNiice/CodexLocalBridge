namespace CodexLocalBridge.Core.Telemetry;

internal sealed record BridgeStatisticsSnapshot(
    string Version,
    long UptimeSeconds,
    string NamespaceMode,
    string ToolProfile,
    RouteStatisticsSnapshot Local,
    RouteStatisticsSnapshot Cloud,
    IReadOnlyList<RequestSnapshot> ActiveRequests,
    IReadOnlyList<RequestSnapshot> RecentRequests);

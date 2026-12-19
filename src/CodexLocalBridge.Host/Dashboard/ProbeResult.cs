namespace CodexLocalBridge.Host.Dashboard;

internal sealed record ProbeResult(bool Passed, string Message, long DurationMs, string? Model = null, IReadOnlyList<string>? Checks = null);

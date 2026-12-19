namespace CodexLocalBridge.Core.Telemetry;

internal sealed record RequestDetails(string Method, string Endpoint, string Adapter, string? ToolProfile, string? NamespaceMode, string? RequestedEffort, string? AppliedEffort, long? PreparationMs);

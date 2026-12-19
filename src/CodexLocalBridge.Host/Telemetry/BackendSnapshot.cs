namespace CodexLocalBridge.Host.Telemetry;

internal sealed record BackendSnapshot(bool? Reachable, bool RunningModelsAvailable, IReadOnlyList<RunningModelSnapshot> RunningModels, string Status);

internal sealed record RunningModelSnapshot(string Model, string State);

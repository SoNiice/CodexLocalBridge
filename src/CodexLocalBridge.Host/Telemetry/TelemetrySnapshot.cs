namespace CodexLocalBridge.Host.Telemetry;

internal sealed record TelemetrySnapshot(DateTimeOffset? SampledAt, HardwareSnapshot Hardware, BackendSnapshot Backend);

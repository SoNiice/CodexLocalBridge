namespace CodexLocalBridge.Host.Telemetry;

internal sealed record GpuSnapshot(string Name, double? MemoryTotalMiB, double? MemoryUsedMiB, double? UtilizationPercent, double? TemperatureCelsius, double? PowerWatts);

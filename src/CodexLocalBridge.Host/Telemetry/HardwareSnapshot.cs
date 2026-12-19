namespace CodexLocalBridge.Host.Telemetry;

internal sealed record HardwareSnapshot(double? CpuPercent, ulong? MemoryTotalBytes, ulong? MemoryUsedBytes, IReadOnlyList<GpuSnapshot> Gpus, string GpuSource);

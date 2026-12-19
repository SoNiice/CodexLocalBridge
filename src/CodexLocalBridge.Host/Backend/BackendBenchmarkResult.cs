using CodexLocalBridge.Core.Telemetry;

namespace CodexLocalBridge.Host.Backend;

internal sealed record BackendBenchmarkResult(string Model, DateTimeOffset Time, long HeadersMilliseconds, long FirstBodyMilliseconds, long TotalMilliseconds, long ResponseBytes, InferenceMetrics? Metrics);

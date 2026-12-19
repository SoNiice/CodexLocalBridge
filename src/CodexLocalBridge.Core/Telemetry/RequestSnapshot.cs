namespace CodexLocalBridge.Core.Telemetry;

internal sealed record RequestSnapshot(
    string Id,
    string Route,
    string? Model,
    DateTimeOffset StartedAt,
    long? OriginalBytes,
    long? ForwardedBytes,
    int NamespaceFunctions,
    int FilteredNamespaces,
    string Status,
    int? HttpStatus,
    long? HeadersMs,
    long? FirstBodyMs,
    long DurationMs,
    long? ResponseBytes,
    int RestoredCalls,
    InferenceMetrics? Inference = null,
    RequestDetails? Details = null,
    int? ReturnedHttpStatus = null,
    string? ErrorKind = null);

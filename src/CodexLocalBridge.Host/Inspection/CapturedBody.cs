namespace CodexLocalBridge.Host.Inspection;

internal sealed record CapturedBody(string Text, long ObservedBytes, int CapturedBytes, bool Truncated, bool Complete, string? Base64);
internal sealed record CaptureChunk(string Direction, long ElapsedMs, int Bytes);
internal sealed record TrafficSnapshot(string Id, string Route, string Method, string Endpoint, string? Model, DateTimeOffset StartedAt, string ToolProfile, string NamespaceMode,
    IReadOnlyDictionary<string, string> IncomingHeaders, IReadOnlyDictionary<string, string> ForwardedHeaders, IReadOnlyDictionary<string, string> UpstreamHeaders, IReadOnlyDictionary<string, string> ReturnedHeaders,
    CapturedBody Incoming, CapturedBody Forwarded, CapturedBody Upstream, CapturedBody Returned, IReadOnlyList<CaptureChunk> Chunks, bool Finished, string? Outcome);

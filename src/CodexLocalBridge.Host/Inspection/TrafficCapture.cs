using System.Diagnostics;

namespace CodexLocalBridge.Host.Inspection;

internal sealed class TrafficCapture(string id, string route, string method, string endpoint, string? model, string profile, string mode, int limit)
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly BodyCapture _incoming = new(limit);
    private readonly BodyCapture _forwarded = new(limit);
    private readonly BodyCapture _upstream = new(limit);
    private readonly BodyCapture _returned = new(limit);
    private readonly List<CaptureChunk> _chunks = [];
    private IReadOnlyDictionary<string, string> _incomingHeaders = new Dictionary<string, string>();
    private IReadOnlyDictionary<string, string> _forwardedHeaders = new Dictionary<string, string>();
    private IReadOnlyDictionary<string, string> _upstreamHeaders = new Dictionary<string, string>();
    private IReadOnlyDictionary<string, string> _returnedHeaders = new Dictionary<string, string>();
    private bool _finished;
    private bool _cleared;
    private string? _outcome;

    public string Id => id;
    public bool Finished
    {
        get
        {
            lock (_gate)
                return _finished;
        }
    }

    public void CaptureRequests(IHeaderDictionary headers, ReadOnlyMemory<byte>? original, ReadOnlyMemory<byte>? forwarded)
    {
        lock (_gate)
        {
            if (_cleared)
                return;
            _incomingHeaders = SafeHeaders.Read(headers);
            if (original is { } input)
            {
                _incoming.Append(input.Span);
                _incoming.Complete();
            }
            if (forwarded is { } output)
            {
                _forwarded.Append(output.Span);
                _forwarded.Complete();
            }
        }
    }

    public void CaptureForwardedHeaders(HttpRequestMessage message)
    {
        lock (_gate)
        {
            if (!_cleared)
            {
                IEnumerable<KeyValuePair<string, IEnumerable<string>>> contentHeaders = message.Content is null ? [] : message.Content.Headers;
                _forwardedHeaders = SafeHeaders.Read(message.Headers.Concat(contentHeaders));
            }
        }
    }

    public void CaptureUpstreamHeaders(HttpResponseMessage response)
    {
        lock (_gate)
        {
            if (!_cleared)
                _upstreamHeaders = SafeHeaders.Read(response.Headers.Concat(response.Content.Headers));
        }
    }

    public void CaptureRequestChunk(ReadOnlySpan<byte> bytes)
    {
        lock (_gate)
        {
            if (_cleared)
                return;
            _incoming.Append(bytes);
            _forwarded.Append(bytes);
        }
    }

    public void CompleteRequest()
    {
        lock (_gate)
        {
            _incoming.Complete();
            _forwarded.Complete();
        }
    }

    public void CaptureUpstream(ReadOnlySpan<byte> bytes) => CaptureResponse(_upstream, "upstream", bytes);
    public void CaptureReturned(ReadOnlySpan<byte> bytes) => CaptureResponse(_returned, "returned", bytes);

    public void CompleteResponse()
    {
        lock (_gate)
        {
            if (_cleared)
                return;
            _upstream.Complete();
            _returned.Complete();
        }
    }

    public void Finish(string outcome, IHeaderDictionary headers)
    {
        lock (_gate)
        {
            _finished = true;
            _outcome = outcome;
            if (!_cleared)
                _returnedHeaders = SafeHeaders.Read(headers);
        }
    }

    public TrafficSnapshot? Snapshot()
    {
        lock (_gate)
        {
            if (_cleared)
                return null;
            return new TrafficSnapshot(id, route, method, endpoint, model, _startedAt, profile, mode, _incomingHeaders, _forwardedHeaders, _upstreamHeaders, _returnedHeaders,
                _incoming.Snapshot(), _forwarded.Snapshot(), _upstream.Snapshot(), _returned.Snapshot(), _chunks.ToArray(), _finished, _outcome);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _cleared = true;
            _incoming.Clear();
            _forwarded.Clear();
            _upstream.Clear();
            _returned.Clear();
            _chunks.Clear();
        }
    }

    private void CaptureResponse(BodyCapture body, string direction, ReadOnlySpan<byte> bytes)
    {
        lock (_gate)
        {
            if (_cleared || bytes.IsEmpty)
                return;
            body.Append(bytes);
            if (_chunks.Count < 256)
                _chunks.Add(new CaptureChunk(direction, _clock.ElapsedMilliseconds, bytes.Length));
        }
    }
}

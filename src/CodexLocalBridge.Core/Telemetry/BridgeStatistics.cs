using System.Diagnostics;
using CodexLocalBridge.Core.IO;

namespace CodexLocalBridge.Core.Telemetry;

internal sealed class BridgeStatistics
{
    private const int RecentLimit = 100;
    private const int ActiveSnapshotLimit = 128;
    private readonly object _gate = new();
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private readonly RouteCounters _local = new();
    private readonly RouteCounters _cloud = new();
    private readonly Dictionary<string, RequestSnapshot> _activeRequests = new(StringComparer.Ordinal);
    private readonly Queue<RequestSnapshot> _recentRequests = new();

    public void Begin(bool isCloud, long? originalBytes, long? forwardedBytes, int mappedFunctions, int filteredNamespaces, string? id = null, string? model = null, RequestDetails? details = null)
    {
        lock (_gate)
        {
            var counters = isCloud ? _cloud : _local;
            counters.Started++;
            counters.Active++;
            counters.PeakActive = Math.Max(counters.PeakActive, counters.Active);

            if (originalBytes is long original)
                counters.OriginalKnownBytes += original;
            else
                counters.UnknownOriginalSizes++;

            if (forwardedBytes is long forwarded)
                counters.ForwardedKnownBytes += forwarded;
            else
                counters.UnknownForwardedSizes++;

            counters.NamespaceFunctionsOffered += mappedFunctions;
            counters.NamespacesFiltered += filteredNamespaces;

            if (id is not null)
                _activeRequests.Add(id, new RequestSnapshot(id, isCloud ? "cloud" : "local", model, DateTimeOffset.UtcNow, originalBytes, forwardedBytes, mappedFunctions, filteredNamespaces, "Waiting for upstream", null, null, null, 0, null, 0, Details: details));
        }
    }

    public void Headers(string id, int status, long elapsedMs)
    {
        lock (_gate)
        {
            if (_activeRequests.TryGetValue(id, out var request))
                _activeRequests[id] = request with
                {
                    HttpStatus = status,
                    HeadersMs = elapsedMs,
                    Status = "Waiting for body"
                };
        }
    }

    public void FirstBody(string id, long elapsedMs)
    {
        lock (_gate)
        {
            if (_activeRequests.TryGetValue(id, out var request))
                _activeRequests[id] = request with
                {
                    FirstBodyMs = elapsedMs,
                    Status = "Receiving response"
                };
        }
    }

    public RequestSnapshot? Finish(bool isCloud, ForwardOutcome outcome, long durationMs, long? firstBodyMs, long finishedCopyBytes, int restoredCalls, string? id = null, InferenceMetrics? inference = null, bool recordHistory = true, int? returnedHttpStatus = null, string? errorKind = null)
    {
        lock (_gate)
        {
            var counters = isCloud ? _cloud : _local;
            if (id is not null && !_activeRequests.ContainsKey(id))
                return null;

            if (counters.Active <= 0)
                throw new InvalidOperationException("Request accounting is unbalanced.");

            counters.Active--;
            counters.TotalDurationMs += durationMs;
            counters.RestoredCalls += restoredCalls;

            if (firstBodyMs is long first)
            {
                counters.FirstBodySamples++;
                counters.TotalFirstBodyMs += first;
            }

            switch (outcome)
            {
                case ForwardOutcome.Completed:
                    counters.Completed++;
                    break;
                case ForwardOutcome.HttpError:
                    counters.HttpErrors++;
                    break;
                case ForwardOutcome.Failed:
                    counters.Failed++;
                    break;
                case ForwardOutcome.TimedOut:
                    counters.TimedOut++;
                    break;
                case ForwardOutcome.Cancelled:
                    counters.Cancelled++;
                    break;
            }

            if (outcome is ForwardOutcome.Completed or ForwardOutcome.HttpError)
                counters.ResponseBytesOnFinishedCopies += finishedCopyBytes;

            if (id is not null && _activeRequests.Remove(id, out var request))
            {
                var finished = request with
                {
                    Status = outcome.ToString(),
                    FirstBodyMs = firstBodyMs,
                    DurationMs = durationMs,
                    ResponseBytes = outcome is ForwardOutcome.Completed or ForwardOutcome.HttpError ? finishedCopyBytes : null,
                    RestoredCalls = restoredCalls,
                    Inference = outcome == ForwardOutcome.Completed ? inference : null,
                    ReturnedHttpStatus = returnedHttpStatus,
                    ErrorKind = errorKind
                };
                if (recordHistory)
                {
                    _recentRequests.Enqueue(finished);
                    while (_recentRequests.Count > RecentLimit)
                        _recentRequests.Dequeue();
                }
                return finished;
            }
            return null;
        }
    }

    public void ClearRecent()
    {
        lock (_gate)
            _recentRequests.Clear();
    }

    public BridgeStatisticsSnapshot Snapshot(string mode, string profile)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var active = _activeRequests.Values.OrderByDescending(request => request.StartedAt).Take(ActiveSnapshotLimit)
                .Select(request => request with { DurationMs = Math.Max(0, (long)(now - request.StartedAt).TotalMilliseconds) }).ToArray();

            return new BridgeStatisticsSnapshot(BridgeLimits.Version, (long)_uptime.Elapsed.TotalSeconds, mode, profile, _local.Snapshot(), _cloud.Snapshot(), active, _recentRequests.Reverse().ToArray());
        }
    }

    private sealed class RouteCounters
    {
        public long Started
        {
            get; set;
        }
        public long Active
        {
            get; set;
        }
        public long PeakActive
        {
            get; set;
        }
        public long Completed
        {
            get; set;
        }
        public long HttpErrors
        {
            get; set;
        }
        public long Failed
        {
            get; set;
        }
        public long TimedOut
        {
            get; set;
        }
        public long Cancelled
        {
            get; set;
        }
        public long OriginalKnownBytes
        {
            get; set;
        }
        public long ForwardedKnownBytes
        {
            get; set;
        }
        public long UnknownOriginalSizes
        {
            get; set;
        }
        public long UnknownForwardedSizes
        {
            get; set;
        }
        public long ResponseBytesOnFinishedCopies
        {
            get; set;
        }
        public long FirstBodySamples
        {
            get; set;
        }
        public long TotalFirstBodyMs
        {
            get; set;
        }
        public long TotalDurationMs
        {
            get; set;
        }
        public long NamespaceFunctionsOffered
        {
            get; set;
        }
        public long NamespacesFiltered
        {
            get; set;
        }
        public long RestoredCalls
        {
            get; set;
        }

        public RouteStatisticsSnapshot Snapshot() => new()
        {
            Started = Started,
            Active = Active,
            PeakActive = PeakActive,
            Completed = Completed,
            UpstreamHttpErrors = HttpErrors,
            Failed = Failed,
            TimedOut = TimedOut,
            Cancelled = Cancelled,
            OriginalKnownBytes = OriginalKnownBytes,
            ForwardedKnownBytes = ForwardedKnownBytes,
            UnknownOriginalSizes = UnknownOriginalSizes,
            UnknownForwardedSizes = UnknownForwardedSizes,
            ResponseBytesOnFinishedCopies = ResponseBytesOnFinishedCopies,
            FirstBodySamples = FirstBodySamples,
            AverageFirstBodyMs = FirstBodySamples == 0 ? null : (double)TotalFirstBodyMs / FirstBodySamples,
            AverageDurationMs = Started == Active ? null : (double)TotalDurationMs / (Started - Active),
            NamespaceFunctionsOffered = NamespaceFunctionsOffered,
            NamespacesFiltered = NamespacesFiltered,
            RestoredCalls = RestoredCalls
        };
    }
}

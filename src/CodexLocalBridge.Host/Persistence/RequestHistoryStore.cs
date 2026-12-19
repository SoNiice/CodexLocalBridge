using System.Text.Json;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Persistence;

internal sealed class RequestHistoryStore : BackgroundService
{
    private const int Retention = 500;
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly ILogger<RequestHistoryStore> _log;
    private readonly LinkedList<RequestSnapshot> _history = new();
    private bool _dirty;

    public RequestHistoryStore(ILogger<RequestHistoryStore> log) : this(log, Path.Combine(AppPaths.Data, "Telemetry", "requests.json")) { }

    internal RequestHistoryStore(ILogger<RequestHistoryStore> log, string path)
    {
        _log = log;
        _path = path;
        if (!File.Exists(path))
            return;
        try
        {
            var saved = JsonSerializer.Deserialize<RequestSnapshot[]>(AtomicFile.Read(path, MaxFileBytes), _json) ?? [];
            foreach (var request in saved.Take(Retention).Reverse())
                _history.AddFirst(request);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.LogWarning("Persistent request history could not be loaded ({Type}).", exception.GetType().Name);
        }
    }

    public RequestSnapshot[] Snapshot()
    {
        lock (_gate)
            return _history.ToArray();
    }

    public void Record(RequestSnapshot request)
    {
        lock (_gate)
        {
            _history.AddFirst(request);
            while (_history.Count > Retention)
                _history.RemoveLast();
            _dirty = true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            AtomicFile.Write(_path, "[]"u8);
            _history.Clear();
            _dirty = false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                Persist();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            Persist();
        }
    }

    internal void Persist()
    {
        lock (_gate)
        {
            if (!_dirty)
                return;
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(_history.ToArray(), _json);
                if (bytes.Length > MaxFileBytes)
                    throw new InvalidDataException("Persistent history exceeds its size limit.");
                AtomicFile.Write(_path, bytes);
                _dirty = false;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Could not save request history ({Type}).", exception.GetType().Name);
            }
        }
    }
}

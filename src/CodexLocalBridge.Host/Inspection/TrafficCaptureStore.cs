using System.Text.Json;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Inspection;

internal sealed class TrafficCaptureStore
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };
    private readonly object _gate = new();
    private readonly string? _path;
    private readonly LinkedList<TrafficCapture> _captures = new();
    private CaptureSettings _settings = CaptureSettings.Default;

    public TrafficCaptureStore(string? path = null, ILogger<TrafficCaptureStore>? logger = null)
    {
        _path = path;
        if (path is null)
            return;

        try
        {
            if (!File.Exists(path))
                return;
            var settings = JsonSerializer.Deserialize<CaptureSettings>(AtomicFile.Read(path, 8192), _json) ?? throw new InvalidDataException("Invalid persisted capture settings.");
            settings.Validate();
            _settings = settings;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException)
        {
            logger?.LogWarning("Capture settings could not be restored ({ErrorType}). Metadata-only capture is active.", exception.GetType().Name);
        }
    }

    public CaptureSettings Settings
    {
        get
        {
            lock (_gate)
                return _settings;
        }
    }

    public TrafficCapture? Begin(string id, bool cloud, string method, string endpoint, string? model, string profile, string mode)
    {
        lock (_gate)
        {
            if (_settings.Mode != "All" && (_settings.Mode != "Local" || cloud))
                return null;
            while (_captures.Count >= _settings.Retention)
            {
                var oldest = _captures.FirstOrDefault(capture => capture.Finished);
                if (oldest is null)
                    return null;
                oldest.Clear();
                _captures.Remove(oldest);
            }
            var item = new TrafficCapture(id, cloud ? "cloud" : "local", method, "/" + endpoint, model, profile, mode, _settings.MaxBodyBytes);
            _captures.AddLast(item);
            return item;
        }
    }

    public TrafficSnapshot? Get(string id)
    {
        lock (_gate)
            return _captures.FirstOrDefault(capture => capture.Id == id)?.Snapshot();
    }

    public void Update(CaptureSettings settings)
    {
        settings.Validate();
        lock (_gate)
        {
            if (_path is not null)
                AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(settings, _json));
            ClearLocked();
            _settings = settings;
        }
    }

    public void Clear()
    {
        lock (_gate)
            ClearLocked();
    }

    private void ClearLocked()
    {
        foreach (var capture in _captures)
            capture.Clear();
        _captures.Clear();
    }
}

using System.Text.Json;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Configuration;

internal sealed class RuntimeSettingsStore
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };
    private readonly object _gate = new();
    private readonly string? _path;
    private RuntimeSettings _current;

    public RuntimeSettingsStore(RuntimeSettings initial, string? path = null)
    {
        initial.Validate();
        Initial = initial;
        _path = path;
        _current = initial;
        if (path is not null && File.Exists(path))
        {
            var stored = JsonSerializer.Deserialize<RuntimeSettings>(AtomicFile.Read(path, 8192), _json) ?? throw new InvalidDataException("Invalid persisted runtime settings.");
            stored.Validate();
            _current = stored;
        }
    }

    public RuntimeSettings Initial
    {
        get;
    }
    public RuntimeSettings Current => Volatile.Read(ref _current);

    public void Update(RuntimeSettings settings)
    {
        settings.Validate();
        lock (_gate)
        {
            if (_path is not null)
                AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(settings, _json));
            Volatile.Write(ref _current, settings);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            if (_path is not null && File.Exists(_path))
                File.Delete(_path);
            Volatile.Write(ref _current, Initial);
        }
    }
}

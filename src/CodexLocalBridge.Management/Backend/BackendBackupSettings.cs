using System.Text.Json;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Management.Backend;

internal sealed class BackendBackupSettings
{
    public const int DefaultRetention = 20;
    public const int MaximumRetention = 200;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly object _sync = new();
    private readonly string _path;

    public BackendBackupSettings(string path)
    {
        _path = path;
        if (!File.Exists(path))
            return;
        try
        {
            var stored = JsonSerializer.Deserialize<Persisted>(AtomicFile.Read(path, 4096), _json);
            if (stored is { Retention: > 0 and <= MaximumRetention })
                Retention = stored.Retention;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Retention = DefaultRetention;
        }
    }

    public int Retention { get; private set; } = DefaultRetention;

    public int Set(int retention)
    {
        if (retention is < 1 or > MaximumRetention)
            throw new ArgumentException($"Backup retention must be between 1 and {MaximumRetention} files.");
        lock (_sync)
        {
            Retention = retention;
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(new Persisted(retention), _json));
        }
        return retention;
    }

    private sealed record Persisted(int Retention);
}

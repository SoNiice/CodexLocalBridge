using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Management.Integration;

internal sealed partial class CodexStateFiles(string home)
{
    private const int StateLimit = 1024 * 1024;
    private const int CatalogLimit = 16 * 1024 * 1024;
    private const int ConfigLimit = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private string JournalPath => Path.Combine(DirectoryPath, "pending-transaction.json");
    public string DirectoryPath => Path.Combine(home, "local-bridge");
    public string StatePath => Path.Combine(DirectoryPath, "state.json");
    public string CatalogPath => Path.Combine(DirectoryPath, "models.json");
    public string ConfigPath => Path.Combine(home, "config.toml");
    private string BackupsPath => Path.Combine(DirectoryPath, "Backups");

    public FileStream Acquire()
    {
        Directory.CreateDirectory(DirectoryPath);
        return new FileStream(Path.Combine(DirectoryPath, "management.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public CodexFilesSnapshot Read() => new(ReadOptional(StatePath, StateLimit), ReadOptional(CatalogPath, CatalogLimit), ReadOptional(ConfigPath, ConfigLimit));

    public byte[] ReadCloudCache() => AtomicFile.Read(Path.Combine(home, "models_cache.json"), CatalogLimit);

    public string? LatestBackup => Directory.Exists(BackupsPath) ? Directory.EnumerateDirectories(BackupsPath, "backup-*").Select(Path.GetFileName).OfType<string>().Where(name => BackupName().IsMatch(name) && File.Exists(Path.Combine(BackupsPath, name, "manifest.json"))).OrderDescending(StringComparer.Ordinal).FirstOrDefault() : null;

    public CodexFilesSnapshot ReadBackup(string name)
    {
        if (!BackupName().IsMatch(name))
            throw new ArgumentException("Invalid backup identifier.");
        var directory = Path.Combine(BackupsPath, name);
        var manifest = JsonSerializer.Deserialize<BackupManifest>(AtomicFile.Read(Path.Combine(directory, "manifest.json"), 4096), _json) ?? throw new InvalidDataException("Invalid backup manifest.");
        var snapshot = new CodexFilesSnapshot(ReadOptional(Path.Combine(directory, "state.json"), StateLimit), ReadOptional(Path.Combine(directory, "models.json"), CatalogLimit), ReadOptional(Path.Combine(directory, "config.toml"), ConfigLimit));
        if (manifest != Manifest(snapshot))
            throw new InvalidDataException("Backup integrity verification failed.");
        return snapshot;
    }

    public void Recover()
    {
        if (!File.Exists(JournalPath))
            return;

        var journal = JsonSerializer.Deserialize<TransactionJournal>(AtomicFile.Read(JournalPath, 8192), _json) ?? throw new InvalidDataException("Invalid transaction journal.");
        var previous = ReadBackup(journal.Backup);
        var current = Read();
        var before = Manifest(previous);
        var now = Manifest(current);
        if (!MatchesEither(now.State, before.State, journal.Next.State) || !MatchesEither(now.Catalog, before.Catalog, journal.Next.Catalog) || !MatchesEither(now.Config, before.Config, journal.Next.Config))
            throw new InvalidDataException("An interrupted transaction conflicts with external changes. Restore a matching backup before continuing.");

        Apply(current, previous);
        File.Delete(JournalPath);
    }

    public void Commit(CodexFilesSnapshot expected, CodexFilesSnapshot next)
    {
        if (File.Exists(JournalPath))
            throw new InvalidOperationException("Recover the previous transaction before committing.");
        if (Manifest(Read()) != Manifest(expected))
            throw new InvalidOperationException("Codex files changed during the operation. Close Codex and retry.");
        if (next.State?.Length > StateLimit || next.Catalog?.Length > CatalogLimit || next.Config?.Length > ConfigLimit)
            throw new InvalidDataException("Managed files exceed their size limits.");
        if (Manifest(expected) == Manifest(next))
            return;

        var backup = SaveBackup(expected);
        var journal = new TransactionJournal(backup, Manifest(next));
        AtomicFile.Write(JournalPath, JsonSerializer.SerializeToUtf8Bytes(journal, _json));
        try
        {
            Apply(expected, next);
            File.Delete(JournalPath);
        }
        catch
        {
            Recover();
            throw;
        }
    }

    private string SaveBackup(CodexFilesSnapshot snapshot)
    {
        var name = "backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        var directory = Path.Combine(BackupsPath, name);
        Directory.CreateDirectory(directory);
        if (snapshot.State is not null)
            AtomicFile.Write(Path.Combine(directory, "state.json"), snapshot.State);
        if (snapshot.Catalog is not null)
            AtomicFile.Write(Path.Combine(directory, "models.json"), snapshot.Catalog);
        if (snapshot.Config is not null)
            AtomicFile.Write(Path.Combine(directory, "config.toml"), snapshot.Config);
        AtomicFile.Write(Path.Combine(directory, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(Manifest(snapshot), _json));
        return name;
    }

    private void Apply(CodexFilesSnapshot previous, CodexFilesSnapshot next)
    {
        WriteChanged(CatalogPath, previous.Catalog, next.Catalog);
        WriteChanged(StatePath, previous.State, next.State);
        WriteChanged(ConfigPath, previous.Config, next.Config);
    }

    private static void WriteChanged(string path, byte[]? previous, byte[]? next)
    {
        if (Hash(previous) == Hash(next))
            return;
        if (next is null)
            File.Delete(path);
        else
            AtomicFile.Write(path, next);
    }

    private static bool MatchesEither(string? value, string? before, string? after) => value == before || value == after;
    private static string? Hash(byte[]? bytes) => bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));
    private static BackupManifest Manifest(CodexFilesSnapshot snapshot) => new(Hash(snapshot.State), Hash(snapshot.Catalog), Hash(snapshot.Config));
    private static byte[]? ReadOptional(string path, int limit) => File.Exists(path) ? AtomicFile.Read(path, limit) : null;

    [GeneratedRegex("^backup-[0-9]{21}-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    private sealed record BackupManifest(string? State, string? Catalog, string? Config);
    private sealed record TransactionJournal(string Backup, BackupManifest Next);
}

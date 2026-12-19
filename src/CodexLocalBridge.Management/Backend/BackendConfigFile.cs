using System.Security.Cryptography;
using System.Text;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Management.Backend;

internal sealed class BackendConfigFile(string path, string backupDirectory)
{
    private static readonly UTF8Encoding _utf8 = new(false, true);

    public BackendConfigSnapshot Read()
    {
        var file = ReadBytes();
        return new BackendConfigSnapshot(path, Revision(file), Decode(file));
    }

    public BackendConfigSnapshot Save(string text, string revision)
    {
        var original = ReadBytes();
        if (!string.Equals(revision, Revision(original), StringComparison.Ordinal))
            throw new InvalidOperationException("The selected configuration changed on disk. Reload it before saving.");
        BackendYamlEditor.Validate(text);
        var bytes = _utf8.GetBytes(text);
        if (original.AsSpan().StartsWith(Encoding.UTF8.Preamble))
            bytes = [.. Encoding.UTF8.Preamble, .. bytes];
        if (bytes.Length > BackendYamlEditor.MaximumBytes)
            throw new ArgumentException("The configuration exceeds 1 MiB.");
        if (original.AsSpan().SequenceEqual(bytes))
            return new BackendConfigSnapshot(path, revision, text);

        var backup = Path.Combine(backupDirectory, $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}-{PathFingerprint()}-{Path.GetFileName(path)}.bak");
        AtomicFile.Write(backup, original);
        if (!ReadBytes().AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("The configuration changed while saving. Reload it before continuing.");
        AtomicFile.Write(path, bytes);
        return new BackendConfigSnapshot(path, Revision(bytes), text, backup);
    }

    public BackendBackupEntry[] Backups() => [.. Enumerate().Take(100)];

    public int Prune(int retention)
    {
        var entries = Enumerate();
        if (entries.Count <= retention)
            return 0;
        var removed = 0;
        foreach (var entry in entries.Skip(retention))
        {
            try
            {
                File.Delete(Path.Combine(backupDirectory, entry.Id));
                removed++;
            }
            catch (IOException)
            {
            }
        }
        return removed;
    }

    private List<BackendBackupEntry> Enumerate()
    {
        if (!Directory.Exists(backupDirectory))
            return [];
        var suffix = "-" + PathFingerprint() + "-" + Path.GetFileName(path) + ".bak";
        var legacySuffix = "-" + Path.GetFileName(path) + ".bak";
        var result = new List<BackendBackupEntry>();
        foreach (var file in new DirectoryInfo(backupDirectory).EnumerateFiles("*.bak", SearchOption.TopDirectoryOnly))
        {
            var own = file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
            var legacy = !own && IsLegacyBackup(file.Name, legacySuffix);
            if ((!own && !legacy) || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > BackendYamlEditor.MaximumBytes)
                continue;
            result.Add(new BackendBackupEntry(file.Name, file.LastWriteTimeUtc, file.Length, legacy));
        }
        return [.. result.OrderByDescending(entry => entry.Created).ThenByDescending(entry => entry.Id, StringComparer.Ordinal)];
    }

    public string ReadBackup(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id != Path.GetFileName(id) || !Backups().Any(entry => entry.Id == id))
            throw new ArgumentException("Select a listed backup of this configuration.");
        return Decode(AtomicFile.Read(Path.Combine(backupDirectory, id), BackendYamlEditor.MaximumBytes));
    }

    private string PathFingerprint() => Convert.ToHexString(SHA256.HashData(_utf8.GetBytes(Path.GetFullPath(path))))[..16];

    private static bool IsLegacyBackup(string name, string suffix)
    {
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return false;
        var prefix = name[..^suffix.Length];
        return prefix.Length == 51 && prefix[18] == '-' && Guid.TryParseExact(prefix[19..], "N", out _);
    }

    private byte[] ReadBytes()
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !new[] { ".yaml", ".yml" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Select an existing local YAML file in the tray's llama-swap configuration.");
        return AtomicFile.Read(path, BackendYamlEditor.MaximumBytes);
    }

    private string Revision(byte[] bytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(_utf8.GetBytes(Path.GetFullPath(path)));
        hash.AppendData(new byte[] { 0 });
        hash.AppendData(bytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            var content = bytes.AsSpan();
            if (content.StartsWith(Encoding.UTF8.Preamble))
                content = content[Encoding.UTF8.Preamble.Length..];
            return _utf8.GetString(content);
        }
        catch (DecoderFallbackException exception)
        {
            throw new ArgumentException("The configuration is not valid UTF-8.", exception);
        }
    }
}

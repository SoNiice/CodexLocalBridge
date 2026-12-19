using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Management.Integration;
using CodexLocalBridge.Management.Persistence;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class Phase5ManagementTests
{
    private static readonly byte[] _cloud = """{"models":[{"slug":"gpt-test","display_name":"Cloud","visibility":"list","priority":10,"supported_reasoning_levels":[{"effort":"persistent"},{"effort":"high"}],"default_reasoning_level":"persistent"}]}"""u8.ToArray();

    [Fact]
    public void RegistrationPreservesCloudAndRouteAndSupportsDisableReenable()
    {
        var editor = CatalogEditor.Prepare(_cloud);
        var route = editor.Route;
        var registration = Registration("custom:test");
        editor.Upsert(registration);
        var first = editor.Build(null);
        var catalog = BridgeCatalog.LoadBytes(first.State, first.Catalog, true);
        Assert.True(catalog.IsCloud("gpt-test"));
        Assert.True(catalog.IsLocal(registration.Id));
        Assert.Equal("Namespace", catalog.PolicyFor(registration.Id).Adapter);
        Assert.Equal("high", catalog.Models.Single(model => !model.IsLocal).DefaultReasoningLevel);
        Assert.Equal("/codex/" + route + "/v1", catalog.SharedPrefix);
        Assert.Equal("verified", catalog.Checksum);

        editor = CatalogEditor.Load(first);
        editor.Upsert(registration with
        {
            Enabled = false
        });
        var disabled = editor.Build(null);
        catalog = BridgeCatalog.LoadBytes(disabled.State, disabled.Catalog, true);
        Assert.False(catalog.IsLocal(registration.Id));
        Assert.False(catalog.IsCloud(registration.Id));
        Assert.False(catalog.Registrations.Single().Enabled);
        Assert.Equal(0, catalog.LocalCount);
        Assert.Equal("/codex/" + route + "/v1", catalog.SharedPrefix);

        editor = CatalogEditor.Load(disabled);
        editor.Upsert(registration with
        {
            Name = "Renamed"
        });
        var enabled = editor.Build(null);
        catalog = BridgeCatalog.LoadBytes(enabled.State, enabled.Catalog, true);
        Assert.True(catalog.IsLocal(registration.Id));
        Assert.Equal("Renamed", catalog.Registrations.Single().Name);
        editor.Remove(registration.Id);
        var removed = editor.Build(null);
        catalog = BridgeCatalog.LoadBytes(removed.State, removed.Catalog, true);
        Assert.Empty(catalog.Registrations);
        Assert.True(catalog.IsCloud("gpt-test"));
    }

    [Fact]
    public void CloudCollisionAndUnsupportedReasoningAreRejected()
    {
        var editor = CatalogEditor.Prepare(_cloud);
        Assert.Throws<InvalidOperationException>(() => editor.Upsert(Registration("GPT-TEST")));
        var registration = Registration("local:test");
        Assert.Throws<ArgumentException>(() => (registration with { CompactAt = 262144 }).Validate());
        Assert.Throws<ArgumentException>(() => (registration with { Policy = new ModelPolicy("Qwen4"), ReasoningLevels = ["medium"], DefaultReasoningLevel = "medium" }).Validate());
    }

    [Fact]
    public void ManagedTomlPreservesUnrelatedSettingsAndRejectsBrokenMarkers()
    {
        const string original = "approval_policy = \"on-request\"\n[features]\nexample = true\n";
        var path = Path.Combine("C:\\AI", "models.json");
        var url = "http://127.0.0.1:47110/codex/" + new string('a', 64) + "/v1";
        var installed = CodexManagedConfig.Install(original, path, url);
        Assert.True(CodexManagedConfig.IsInstalled(installed, path, url));
        Assert.Equal(original, CodexManagedConfig.Remove(installed));
        var repaired = CodexManagedConfig.Install(installed, path, url);
        Assert.Equal(installed, repaired);
        Assert.Throws<InvalidOperationException>(() => CodexManagedConfig.Remove(installed.Replace("# END CODEX LOCAL BRIDGE TOP", "")));
        Assert.Throws<InvalidOperationException>(() => CodexManagedConfig.Install("model_provider = \"other\"\n", path, url));
    }

    [Fact]
    public void TransactionBackupsAndInterruptedRecoveryPreserveMatchingFiles()
    {
        using var directory = new TemporaryDirectory();
        var files = new CodexStateFiles(directory.Path);
        using var fileLock = files.Acquire();
        var empty = files.Read();
        var editor = CatalogEditor.Prepare(_cloud);
        editor.Upsert(Registration("qwen4:test"));
        var first = editor.Build(Encoding.UTF8.GetBytes("example = true\n"));
        files.Commit(empty, first);
        Assert.NotNull(files.LatestBackup);
        var backup = files.ReadBackup(files.LatestBackup!);
        Assert.Null(backup.State);
        Assert.Equal(first.Catalog, files.Read().Catalog);
        editor = CatalogEditor.Load(first);
        editor.Upsert(Registration("qwen4:test") with
        {
            Name = "Different"
        });
        var next = editor.Build(first.Config);
        files.Commit(first, next);
        var previousName = files.LatestBackup!;
        var prior = files.ReadBackup(previousName);
        Assert.Equal(first.Catalog, prior.Catalog);

        var journal = new
        {
            backup = previousName,
            next = new
            {
                state = Hash(next.State),
                catalog = Hash(next.Catalog),
                config = Hash(next.Config)
            }
        };
        AtomicFile.Write(Path.Combine(files.DirectoryPath, "pending-transaction.json"), JsonSerializer.SerializeToUtf8Bytes(journal));
        files.Recover();
        Assert.Equal(first.Catalog, files.Read().Catalog);
        Assert.Equal(first.State, files.Read().State);
        Assert.Equal(first.Config, files.Read().Config);
        Assert.False(File.Exists(Path.Combine(files.DirectoryPath, "pending-transaction.json")));
    }

    [Fact]
    public void RuntimeSettingsPersistAndReset()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "runtime.json");
        var initial = new RuntimeSettings("All", "Coding", 1800, 600, false);
        var store = new RuntimeSettingsStore(initial, path);
        store.Update(initial with
        {
            ToolProfile = "Full"
        });
        var restored = new RuntimeSettingsStore(initial, path);
        Assert.Equal("Full", restored.Current.ToolProfile);
        restored.Reset();
        Assert.Equal(initial, new RuntimeSettingsStore(initial, path).Current);
    }

    private static ModelRegistration Registration(string id) => new(id, "Local test", "", true, 262144, 200540, ["none", "low", "high"], "low", false, new ModelPolicy("Namespace", "Coding", "All"));
    private static string? Hash(byte[]? bytes) => bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("bridge-phase5-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}

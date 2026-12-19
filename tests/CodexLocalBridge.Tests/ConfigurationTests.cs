using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Configuration;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class ConfigurationTests
{
    [Theory]
    [InlineData("invalid")]
    [InlineData("ftp://swap.internal/v1/")]
    [InlineData("http://127.0.0.1:47110/v1/")]
    [InlineData("http://swap.internal/v1/models")]
    [InlineData("http://127.0.0.1:47100/v1/?secret=foo")]
    [InlineData("http://user@127.0.0.1:47100/v1/")]
    public void UnsafeBackendsAreRejected(string backend)
    {
        Assert.Throws<InvalidOperationException>(() => BridgeConfiguration.ParseBackend(backend, 47110));
    }

    [Theory]
    [InlineData("http://127.0.0.1:47100/v1/", "http://127.0.0.1:47100/v1/")]
    [InlineData("https://127.0.0.1:47100/v1/", "https://127.0.0.1:47100/v1/")]
    [InlineData("https://swap.internal/v1/", "https://swap.internal/v1/")]
    [InlineData("http://swap.internal:8080/v1/", "http://swap.internal:8080/v1/")]
    public void RemoteAndPortlessBackendsAreAccepted(string value, string expected)
    {
        var backend = BridgeConfiguration.ParseBackend(value, 47110);
        Assert.Equal(expected, backend.AbsoluteUri);
    }

    [Fact]
    public void RuntimeSettingsAreValidatedBeforePublication()
    {
        var initial = new RuntimeSettings("All", "Coding", 1800, 600, false);
        var store = new RuntimeSettingsStore(initial);
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Update(initial with { ToolProfile = "invalid" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Update(initial with { FirstByteTimeoutSeconds = -1 }));
        Assert.Equal(initial, store.Current);

        var updated = initial with
        {
            ToolProfile = "Full"
        };
        store.Update(updated);
        Assert.Equal(updated, store.Current);
        store.Reset();
        Assert.Equal(initial, store.Current);
    }

    [Fact]
    public void LegacyCatalogMigrationAndChecksumAreCompatible()
    {
        var directory = Directory.CreateTempSubdirectory("bridge-tests-");
        try
        {
            var route = new string('a', 64);
            var bytes = Encoding.UTF8.GetBytes("""{"models":[{"slug":"qwen4:test","display_name":"Local test","context_window":262144,"auto_compact_token_limit":200540},{"slug":"cloud:test","display_name":"Cloud test"}]}""");
            File.WriteAllBytes(Path.Combine(directory.FullName, "models.json"), bytes);
            var statePath = Path.Combine(directory.FullName, "state.json");
            File.WriteAllText(statePath, JsonSerializer.Serialize(new
            {
                route,
                localModels = new[] { "qwen4:test" }
            }));

            var legacy = BridgeCatalog.LoadDirectory(directory.FullName, false);
            Assert.Equal("unsealed", legacy.Checksum);
            Assert.Equal("/codex/" + route + "/v1", legacy.SharedPrefix);
            Assert.Equal(1, legacy.LocalCount);
            Assert.Equal(1, legacy.CloudCount);
            Assert.Equal(262144, legacy.Models[0].ContextWindow);
            Assert.Equal(200540, legacy.Models[0].CompactAt);
            Assert.Throws<BridgeStateException>(() => BridgeCatalog.LoadDirectory(directory.FullName, true));

            File.WriteAllText(statePath, JsonSerializer.Serialize(new
            {
                route,
                localModels = new[] { "qwen4:test" },
                catalogSha256 = Convert.ToHexString(SHA256.HashData(bytes))
            }));
            var sealedCatalog = BridgeCatalog.LoadDirectory(directory.FullName, true);
            Assert.Equal("verified", sealedCatalog.Checksum);
            Assert.Equal(bytes, sealedCatalog.CatalogBytes);
            File.AppendAllText(Path.Combine(directory.FullName, "models.json"), " ");
            Assert.Throws<BridgeStateException>(() => BridgeCatalog.LoadDirectory(directory.FullName, true));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
    [Fact]
    public void PersistedConnectionSettingsOverrideStartupConfiguration()
    {
        var initial = new RuntimeSettings("All", "Coding", 1800, 600, false);
        var configuration = new BridgeConfiguration(47110, new Uri("http://127.0.0.1:47100/v1/"), false, initial);
        var persisted = initial with
        {
            Port = 48000,
            Backend = "http://127.0.0.1:47200/v1/",
            BackendApiKey = " secret ",
            RequireCatalogChecksum = true
        };
        configuration.WithPersisted(persisted);
        Assert.Equal(48000, configuration.Port);
        Assert.Equal(new Uri("http://127.0.0.1:47200/v1/"), configuration.Backend);
        Assert.Equal("secret", configuration.BackendApiKey);
        Assert.True(configuration.RequireCatalogChecksum);
        Assert.Throws<ArgumentOutOfRangeException>(() => (initial with { Port = 0 }).Validate());
        Assert.Throws<ArgumentException>(() => (initial with { Port = 47110, Backend = "http://127.0.0.1:47110/v1/" }).Validate());
    }

    [Fact]
    public void BackendAuthorizationAddsBearerOnlyWhenKeyIsSet()
    {
        using var anonymous = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/");
        BackendAuthorization.Apply(anonymous, "   ");
        Assert.Null(anonymous.Headers.Authorization);
        using var authorized = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/");
        BackendAuthorization.Apply(authorized, "key");
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "key"), authorized.Headers.Authorization);
    }
}

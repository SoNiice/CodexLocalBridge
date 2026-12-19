using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexLocalBridge.Host.Updates;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class UpdateTests
{
    [Theory]
    [InlineData("v0.6.0", 0, 6, 0)]
    [InlineData("0.6.0", 0, 6, 0)]
    [InlineData("V1.2.3", 1, 2, 3)]
    public void ParseVersionAcceptsTagFormats(string tag, int major, int minor, int revision)
    {
        var version = GitHubUpdateService.ParseVersion(tag);
        Assert.NotNull(version);
        Assert.Equal(new Version(major, minor, revision), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nightly")]
    [InlineData("release-0.6")]
    public void ParseVersionRejectsJunk(string? tag)
    {
        Assert.Null(GitHubUpdateService.ParseVersion(tag));
    }

    [Fact]
    public void ParseReleaseAcceptsMatchingAssets()
    {
        var release = GitHubUpdateService.ParseRelease(ParseJson(ValidReleaseJson()).RootElement, "0.5.7");
        Assert.NotNull(release);
        Assert.Equal(new Version(0, 6, 0), release!.Version);
        Assert.Contains("githubusercontent.com", release.ZipUrl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("onlyZip")]
    [InlineData("olderVersion")]
    [InlineData("foreignHost")]
    public void ParseReleaseRejectsUnusableReleases(string scenario)
    {
        var json = scenario switch
        {
            "onlyZip" => ValidReleaseJson(replaceZip: true, replaceSha: false, foreign: false, older: false),
            "olderVersion" => ValidReleaseJson(replaceZip: false, replaceSha: false, foreign: false, older: true),
            _ => ValidReleaseJson(replaceZip: false, replaceSha: false, foreign: true, older: false)
        };
        Assert.Null(GitHubUpdateService.ParseRelease(ParseJson(json).RootElement, "0.5.7"));
    }

    [Fact]
    public void ParseReleaseIgnoresGarbage()
    {
        Assert.Null(GitHubUpdateService.ParseRelease(JsonDocument.Parse("\"not an object\"").RootElement, "0.5.7"));
        Assert.Null(GitHubUpdateService.ParseRelease(ParseJson("{}").RootElement, "0.5.7"));
    }

    [Theory]
    [InlineData("0.6.0", "0.5.9", true)]
    [InlineData("0.5.7", "0.5.7", false)]
    [InlineData("0.5.7", "0.5.8", false)]
    public void IsNewerComparesAgainstCurrent(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsNewer(new Version(candidate), current));
    }

    [Fact]
    public void IsGitHubUrlOnlyAllowsExpectedHosts()
    {
        Assert.True(GitHubUpdateService.IsGitHubUrl("https://github.com/a/b/releases/download/v1/x.zip"));
        Assert.True(GitHubUpdateService.IsGitHubUrl("https://objects.githubusercontent.com/x"));
        Assert.False(GitHubUpdateService.IsGitHubUrl("http://github.com/x"));
        Assert.False(GitHubUpdateService.IsGitHubUrl("https://evil.example/x"));
    }

    [Fact]
    public void VerifySha256AcceptsMatchingAndRejectsMismatch()
    {
        var path = Path.Combine(Path.GetTempPath(), "bridge-update-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            File.WriteAllBytes(path, "payload"u8.ToArray());
            var expected = Convert.ToHexString(SHA256.HashData("payload"u8.ToArray())).ToLowerInvariant();
            GitHubUpdateService.VerifySha256(path, expected + "\n");
            var wrong = new string('a', 64);
            var mismatch = Assert.Throws<InvalidDataException>(() => GitHubUpdateService.VerifySha256(path, wrong));
            Assert.Contains("checksum", mismatch.Message, StringComparison.OrdinalIgnoreCase);
            var malformed = Assert.Throws<InvalidDataException>(() => GitHubUpdateService.VerifySha256(path, "no checksum here"));
            Assert.Contains("checksum", malformed.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static JsonDocument ParseJson(string json) => JsonDocument.Parse(json);

    private static string ValidReleaseJson(bool replaceZip = false, bool replaceSha = false, bool foreign = false, bool older = false)
    {
        var tag = older ? "v0.5.0" : "v0.6.0";
        var zipHost = foreign ? "https://evil.example" : "https://objects.githubusercontent.com";
        var shaHost = foreign ? "https://evil.example" : "https://github.com";
        var zipName = replaceZip ? "CodexLocalBridge-0.6.0-win-x64.tar.gz" : "CodexLocalBridge-0.6.0-win-x64.zip";
        var shaName = replaceSha ? "CodexLocalBridge-0.6.0-win-x64.txt" : "CodexLocalBridge-0.6.0-win-x64.zip.sha256";
        var builder = new StringBuilder();
        builder.Append("{\"tag_name\":\"").Append(tag).Append("\",\"html_url\":\"https://github.com/SoNiice/CodexLocalBridge/releases\",\"assets\":[");
        builder.Append("{\"name\":\"").Append(zipName).Append("\",\"browser_download_url\":\"").Append(zipHost).Append("/asset.zip\"},");
        builder.Append("{\"name\":\"").Append(shaName).Append("\",\"browser_download_url\":\"").Append(shaHost).Append("/asset.sha256\"}]}");
        return builder.ToString();
    }
}

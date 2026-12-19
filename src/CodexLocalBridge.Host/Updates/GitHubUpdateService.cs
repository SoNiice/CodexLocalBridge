using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Updates;

internal sealed class GitHubUpdateService
{
    public const string Repository = "SoNiice/CodexLocalBridge";
    private const string LatestReleaseUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    private static readonly HttpClient _apiClient = CreateClient(CheckTimeout);
    private static readonly HttpClient _downloadClient = CreateClient(DownloadTimeout);
    private readonly object _gate = new();
    private readonly string _dismissedPath = Path.Combine(AppPaths.Settings, "update-dismissed.json");
    private string _stagingRoot => Path.Combine(AppPaths.Data, "Updates", "staging");
    private GitHubReleaseInfo? _available;
    private string? _stagedPath;
    private bool _checking;
    private bool _staging;
    private string? _dismissedVersion;

    public GitHubUpdateService()
    {
        _dismissedVersion = ReadDismissedVersion();
    }

    public string CurrentVersion => BridgeLimits.Version;

    public UpdateStatus Snapshot()
    {
        lock (_gate)
        {
            return new UpdateStatus(
                Checking: _checking || _staging,
                CurrentVersion: CurrentVersion,
                AvailableVersion: _available?.Version.ToString(),
                UpdateAvailable: _available is not null,
                Staged: _stagedPath is not null);
        }
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_checking)
                return;
            _checking = true;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CheckTimeout);
            var release = await FetchLatestAsync(timeout.Token);
            lock (_gate)
            {
                _available = release is not null && release.Version.ToString() != _dismissedVersion ? release : null;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException or IOException)
        {
            // Update checks are best effort. A missing repository, no network or a malformed
            // response must never affect the running bridge; keep the current version.
        }
        finally
        {
            lock (_gate)
            {
                _checking = false;
            }
        }
    }

    public void Dismiss()
    {
        lock (_gate)
        {
            if (_available is null)
                return;
            _dismissedVersion = _available.Version.ToString();
            _available = null;
        }
        WriteDismissedVersion(_dismissedVersion);
    }

    public async Task<string> StageAsync(CancellationToken cancellationToken)
    {
        GitHubReleaseInfo release;
        lock (_gate)
        {
            if (_stagedPath is not null)
                return _stagedPath;
            release = _available ?? throw new InvalidOperationException("No update is available.");
            if (_staging)
                throw new InvalidOperationException("An update is already being prepared.");
            _staging = true;
        }
        var target = Path.Combine(_stagingRoot, release.Version.ToString());
        try
        {
            if (!Directory.Exists(target) || Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Any() is false)
            {
                Directory.CreateDirectory(_stagingRoot);
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
                Directory.CreateDirectory(target);
                var zipPath = Path.Combine(_stagingRoot, "download-" + release.Version.ToString() + ".zip");
                try
                {
                    await DownloadAsync(release.ZipUrl, zipPath, cancellationToken);
                    var checksum = await DownloadTextAsync(release.Sha256Url, cancellationToken);
                    VerifySha256(zipPath, checksum);
                    ExtractArchive(zipPath, target);
                    foreach (var stale in Directory.EnumerateDirectories(_stagingRoot))
                    {
                        if (!string.Equals(stale, target, StringComparison.Ordinal))
                            Directory.Delete(stale, recursive: true);
                    }
                }
                catch
                {
                    if (Directory.Exists(target))
                        Directory.Delete(target, recursive: true);
                    throw;
                }
                finally
                {
                    if (File.Exists(zipPath))
                        File.Delete(zipPath);
                }
            }
            lock (_gate)
            {
                _stagedPath = target;
            }
            return target;
        }
        finally
        {
            lock (_gate)
            {
                _staging = false;
            }
        }
    }

    internal static GitHubReleaseInfo? ParseRelease(JsonElement root, string currentVersion)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        var tag = root.TryGetProperty("tag_name", out var tagProperty) && tagProperty.ValueKind == JsonValueKind.String ? tagProperty.GetString() : null;
        var version = ParseVersion(tag);
        if (version is null || !IsNewer(version, currentVersion))
            return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        string? zipUrl = null;
        string? sha256Url = null;
        string? releaseUrl = root.TryGetProperty("html_url", out var html) && html.ValueKind == JsonValueKind.String ? html.GetString() : null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
                continue;
            var name = asset.TryGetProperty("name", out var nameProperty) && nameProperty.ValueKind == JsonValueKind.String ? nameProperty.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var urlProperty) && urlProperty.ValueKind == JsonValueKind.String ? urlProperty.GetString() : null;
            if (name is null || url is null)
                continue;
            if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                zipUrl = url;
            else if (name.EndsWith("-win-x64.zip.sha256", StringComparison.OrdinalIgnoreCase))
                sha256Url = url;
        }
        if (zipUrl is null || sha256Url is null || !IsGitHubUrl(zipUrl) || !IsGitHubUrl(sha256Url))
            return null;
        return new GitHubReleaseInfo(version, zipUrl, sha256Url, releaseUrl ?? LatestReleaseUrl);
    }

    internal static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        var text = tag.Trim();
        if (text[0] is 'v' or 'V')
            text = text[1..];
        return Version.TryParse(text, out var version) ? version : null;
    }

    internal static bool IsNewer(Version candidate, string currentVersion)
    {
        var current = ParseVersion(currentVersion);
        return current is null || candidate > current;
    }

    internal static bool IsGitHubUrl(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    internal static void VerifySha256(string path, string checksumText)
    {
        var match = Regex.Match(checksumText, "[0-9a-fA-F]{64}");
        if (!match.Success)
            throw new InvalidDataException("The update checksum is missing or malformed.");
        var expected = match.Value.ToLowerInvariant();
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected)))
            throw new InvalidDataException("The update checksum does not match the downloaded file.");
    }

    private static void ExtractArchive(string zipPath, string target)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var root = Path.GetFullPath(target);
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (destination != root && !destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("The update archive contains an invalid path.");
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    private static async Task<GitHubReleaseInfo?> FetchLatestAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
        request.Headers.UserAgent.ParseAdd("CodexLocalBridge/" + BridgeLimits.Version);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _apiClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ParseRelease(document.RootElement, BridgeLimits.Version);
    }

    private static async Task DownloadAsync(string url, string destination, CancellationToken cancellationToken)
    {
        var current = url;
        for (var redirect = 0; ; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("CodexLocalBridge/" + BridgeLimits.Version);
            using var response = await _downloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var status = (int)response.StatusCode;
            if (status is >= 300 and <= 399)
            {
                if (redirect >= 3 || response.Headers.Location is not { } location)
                    throw new HttpRequestException("The update download redirected too many times.");
                current = location.ToString();
                if (!IsGitHubUrl(current))
                    throw new HttpRequestException("The update download redirected outside GitHub.");
                continue;
            }
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var file = File.Create(destination);
            await source.CopyToAsync(file, cancellationToken);
            return;
        }
    }

    private static async Task<string> DownloadTextAsync(string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("CodexLocalBridge/" + BridgeLimits.Version);
        using var response = await _downloadClient.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(timeout.Token);
        if (text.Length > 4096)
            throw new InvalidDataException("The update checksum response is too large.");
        return text;
    }

    private static HttpClient CreateClient(TimeSpan timeout) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    {
        Timeout = timeout
    };

    private string? ReadDismissedVersion()
    {
        try
        {
            if (!File.Exists(_dismissedPath))
                return null;
            using var document = JsonDocument.Parse(AtomicFile.Read(_dismissedPath, 1024));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("Version", out var version) && version.ValueKind == JsonValueKind.String
                ? version.GetString()
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void WriteDismissedVersion(string? version)
    {
        try
        {
            AtomicFile.Write(_dismissedPath, JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = version
            }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record UpdateStatus(bool Checking, string CurrentVersion, string? AvailableVersion, bool UpdateAvailable, bool Staged);

internal sealed class UpdateCheckLoop(GitHubUpdateService updates) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await updates.CheckAsync(stoppingToken);
            try
            {
                await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}

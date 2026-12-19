namespace CodexLocalBridge.Host.Updates;

internal sealed record GitHubReleaseInfo(Version Version, string ZipUrl, string Sha256Url, string ReleaseUrl)
{
    public override string ToString() => Version.ToString();
}

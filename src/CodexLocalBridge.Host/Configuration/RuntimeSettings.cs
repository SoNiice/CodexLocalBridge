using CodexLocalBridge.Core.Compatibility;

namespace CodexLocalBridge.Host.Configuration;

internal sealed record RuntimeSettings(
    string NamespaceMode,
    string ToolProfile,
    int FirstByteTimeoutSeconds,
    int CloudFirstByteTimeoutSeconds,
    bool LogHistoryItems,
    int? Port = null,
    string? Backend = null,
    string? BackendApiKey = null,
    bool? RequireCatalogChecksum = null)
{
    public void Validate()
    {
        ToolNamespaceCompatibility.ValidateSettings(NamespaceMode, ToolProfile);
        if (FirstByteTimeoutSeconds is < 0 or > 86400)
            throw new ArgumentOutOfRangeException(nameof(FirstByteTimeoutSeconds), "Local first-byte timeout must be 0-86400 seconds.");
        if (CloudFirstByteTimeoutSeconds is < 0 or > 86400)
            throw new ArgumentOutOfRangeException(nameof(CloudFirstByteTimeoutSeconds), "Cloud first-byte timeout must be 0-86400 seconds.");
        if (Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Port), "Bridge port must be 1-65535.");
        if (Backend is not null)
        {
            try
            {
                BridgeConfiguration.ParseBackend(Backend, Port ?? -1);
            }
            catch (InvalidOperationException exception)
            {
                throw new ArgumentException(exception.Message, exception);
            }
        }
    }
}

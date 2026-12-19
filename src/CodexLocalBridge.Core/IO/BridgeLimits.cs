namespace CodexLocalBridge.Core.IO;

internal static class BridgeLimits
{
    public const string Version = "0.6.3";
    public const int RequestBytes = 128 * 1024 * 1024;
    public const int ResponseBytes = 128 * 1024 * 1024;
    public const int BufferBytes = 16 * 1024;
    public const int CatalogBytes = 16 * 1024 * 1024;
    public const int StateBytes = 1024 * 1024;
}

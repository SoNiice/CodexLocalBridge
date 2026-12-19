namespace CodexLocalBridge.Management.Integration;

internal sealed record CodexFilesSnapshot(byte[]? State, byte[]? Catalog, byte[]? Config);

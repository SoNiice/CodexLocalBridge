namespace CodexLocalBridge.Management.Backend;

internal sealed record BackendBackupEntry(string Id, DateTimeOffset Created, long Bytes, bool Legacy);

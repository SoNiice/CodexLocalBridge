namespace CodexLocalBridge.Management.Backend;

internal sealed record BackendConfigSnapshot(string Path, string Revision, string Text, string? BackupPath = null);

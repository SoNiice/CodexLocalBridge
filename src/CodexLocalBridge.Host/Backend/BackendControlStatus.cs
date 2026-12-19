namespace CodexLocalBridge.Host.Backend;

internal sealed record BackendControlStatus(bool Available, bool Configured, bool Owned, string? ConfigurationPath);

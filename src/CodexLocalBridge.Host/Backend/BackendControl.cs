namespace CodexLocalBridge.Host.Backend;

internal sealed record BackendControl(Func<string?> ConfigurationPath, Func<bool> OwnsRunningBackend, Func<Uri, Task<string>> StartAsync, Func<Task<string>> StopAsync, Func<Uri, Task<string>> RestartAsync);

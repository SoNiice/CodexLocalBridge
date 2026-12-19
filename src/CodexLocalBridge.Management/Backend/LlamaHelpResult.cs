namespace CodexLocalBridge.Management.Backend;

internal sealed record LlamaHelpResult(string Text, LlamaHelpOption[] Options, bool Cached, DateTimeOffset ReadAt);

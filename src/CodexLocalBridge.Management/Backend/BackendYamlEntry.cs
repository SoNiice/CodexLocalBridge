namespace CodexLocalBridge.Management.Backend;

internal sealed record BackendYamlEntry(string Key, string Yaml, int? Parallel, int? ContextSize, BackendModelFields? Fields = null, LlamaArgumentInfo[]? Arguments = null);

namespace CodexLocalBridge.Management.Backend;

internal sealed record BackendYamlEdit(string Scope, string Operation, string Key, string? ValueYaml, bool ReplaceExisting, int? Parallel, int? ContextSize, BackendModelFields? Fields = null, LlamaArgumentEdit[]? Arguments = null, string? FromKey = null);

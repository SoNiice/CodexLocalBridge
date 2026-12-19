namespace CodexLocalBridge.Management.Backend;

internal sealed record LlamaArgumentInfo(string Canonical, string Name, string Label, string Category, string Kind, string? Value, bool Present, bool Editable, string Description);

namespace CodexLocalBridge.Management.Backend;

internal sealed record BackendYamlView(bool StructuredEditingAvailable, BackendYamlEntry[] Sections, BackendYamlEntry[] Models);

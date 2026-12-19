namespace CodexLocalBridge.Host.Configuration;

internal sealed record ModelCatalogEntry(string Id, string Name, bool IsLocal, string? Visibility, int? ContextWindow, int? CompactAt, string? DefaultReasoningLevel);

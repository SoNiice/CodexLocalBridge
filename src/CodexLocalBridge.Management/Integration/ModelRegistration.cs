using System.Text.Json.Nodes;

namespace CodexLocalBridge.Management.Integration;

internal sealed record ModelRegistration(string Id, string Name, string Description, bool Enabled, int ContextWindow, int CompactAt, string[] ReasoningLevels, string? DefaultReasoningLevel, bool Vision, ModelPolicy Policy)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 256 || Id.Any(char.IsControl) || string.IsNullOrWhiteSpace(Name) || Name.Length > 256 || Description is null || Description.Length > 4096)
            throw new ArgumentException("Invalid model identity, display name or description.");
        if (ContextWindow is < 8192 or > 2097152 || CompactAt < 4096 || CompactAt >= ContextWindow * 95L / 100)
            throw new ArgumentException("Choose a context window of 8192–2097152 tokens and a compaction limit below 95% of that window.");
        if (Policy is null || ReasoningLevels is null)
            throw new ArgumentException("Compatibility and reasoning settings are required.");
        Policy.Validate();
        if (ReasoningLevels.Length > 6 || ReasoningLevels.Distinct(StringComparer.Ordinal).Count() != ReasoningLevels.Length || ReasoningLevels.Any(level => level is not ("none" or "minimal" or "low" or "medium" or "high" or "xhigh")))
            throw new ArgumentException("Invalid reasoning levels.");
        if (Policy.Adapter == "Qwen4" && ReasoningLevels.Any(level => level is not ("none" or "low" or "high" or "xhigh")))
            throw new ArgumentException("The Qwen4 adapter supports none, low, high and xhigh.");
        if ((ReasoningLevels.Length == 0 && DefaultReasoningLevel is not null) || (ReasoningLevels.Length > 0 && !ReasoningLevels.Contains(DefaultReasoningLevel, StringComparer.Ordinal)))
            throw new ArgumentException("The default reasoning level must be one of the selected levels.");
    }

    public JsonObject ToCatalogEntry(JsonObject? previous, int priority)
    {
        Validate();
        var entry = previous?.DeepClone().AsObject() ?? JsonNode.Parse("""
            {"base_instructions":"You are a coding assistant. Follow the user instructions, respect permissions, and verify your work.","shell_type":"shell_command","supported_in_api":true,"support_verbosity":false,"supports_reasoning_summary_parameter":false,"supports_reasoning_summaries":false,"default_reasoning_summary":"none","experimental_supported_tools":[],"effective_context_window_percent":95,"supports_search_tool":false,"use_responses_lite":false}
            """)!.AsObject();
        entry["slug"] = Id;
        entry["display_name"] = Name;
        entry["description"] = Description;
        entry["visibility"] = "list";
        entry["priority"] = previous?["priority"]?.DeepClone() ?? JsonValue.Create(priority);
        entry["context_window"] = ContextWindow;
        entry["max_context_window"] = ContextWindow;
        entry["auto_compact_token_limit"] = CompactAt;
        entry["effective_context_window_percent"] = 95;
        entry["truncation_policy"] = new JsonObject { ["mode"] = "tokens", ["limit"] = Math.Min(32000, ContextWindow / 4) };
        entry["input_modalities"] = Vision ? new JsonArray(JsonValue.Create("text"), JsonValue.Create("image")) : new JsonArray(JsonValue.Create("text"));
        entry["supported_reasoning_levels"] = new JsonArray(ReasoningLevels.Select(level => (JsonNode)new JsonObject { ["effort"] = level, ["description"] = "Local reasoning: " + level }).ToArray());
        if (DefaultReasoningLevel is null)
            entry.Remove("default_reasoning_level");
        else
            entry["default_reasoning_level"] = DefaultReasoningLevel;
        return entry;
    }

    public static ModelRegistration FromCatalog(JsonObject entry, bool enabled, ModelPolicy policy)
    {
        var id = entry["slug"]?.GetValue<string>() ?? throw new InvalidDataException("Local catalog entry has no slug.");
        var context = entry["context_window"]?.GetValue<int>() ?? 0;
        var levels = (entry["supported_reasoning_levels"] as JsonArray)?.OfType<JsonObject>().Select(level => level["effort"]?.GetValue<string>()).OfType<string>().ToArray() ?? [];
        var vision = (entry["input_modalities"] as JsonArray)?.Any(item => item?.GetValue<string>() == "image") == true;
        return new ModelRegistration(id, entry["display_name"]?.GetValue<string>() ?? id, entry["description"]?.GetValue<string>() ?? "", enabled, context,
            entry["auto_compact_token_limit"]?.GetValue<int>() ?? (int)(context * 765L / 1000), levels, entry["default_reasoning_level"]?.GetValue<string>(), vision, policy);
    }
}

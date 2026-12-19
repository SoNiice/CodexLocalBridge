using System.Text.RegularExpressions;

namespace CodexLocalBridge.Management.Integration;

internal static partial class CodexManagedConfig
{
    private const string BeginTop = "# BEGIN CODEX LOCAL BRIDGE TOP";
    private const string EndTop = "# END CODEX LOCAL BRIDGE TOP";
    private const string BeginProvider = "# BEGIN CODEX LOCAL BRIDGE PROVIDER";
    private const string EndProvider = "# END CODEX LOCAL BRIDGE PROVIDER";
    private const string ProviderId = "codex_local_bridge";

    public static bool HasMarkers(string text) => text.Contains(BeginTop, StringComparison.Ordinal) || text.Contains(EndTop, StringComparison.Ordinal) || text.Contains(BeginProvider, StringComparison.Ordinal) || text.Contains(EndProvider, StringComparison.Ordinal);

    public static string Remove(string text)
    {
        if (!HasMarkers(text))
        {
            if (ProviderReference().IsMatch(text))
                throw new InvalidOperationException("Bridge provider settings have no managed markers. Restore or repair them manually.");
            return text;
        }

        var remaining = RemoveBlock(RemoveBlock(text, BeginTop, EndTop), BeginProvider, EndProvider);
        if (HasMarkers(remaining) || ProviderReference().IsMatch(remaining))
            throw new InvalidOperationException("Unmanaged bridge settings remain. No configuration was changed.");
        return remaining;
    }

    public static string Install(string original, string catalogPath, string baseUrl)
    {
        var text = Remove(original);
        if (ConflictingOverride().IsMatch(text))
            throw new InvalidOperationException("Existing provider or catalog overrides detected. Resolve them before installing the bridge.");

        var top = string.Join('\n', BeginTop, "model_catalog_json = " + Quote(catalogPath), "model_provider = \"" + ProviderId + "\"", EndTop);
        var provider = string.Join('\n', BeginProvider, "[model_providers." + ProviderId + "]", "name = \"Codex Local Bridge\"", "base_url = " + Quote(baseUrl),
            "wire_api = \"responses\"", "requires_openai_auth = true", "supports_websockets = false", "stream_idle_timeout_ms = 1800000", "capabilities = { remote_compaction = \"unsupported\" }", EndProvider);
        return top + "\n" + text + (text.EndsWith('\n') || text.Length == 0 ? "" : "\n") + provider + "\n";
    }

    public static bool IsInstalled(string text, string catalogPath, string baseUrl)
    {
        if (!HasMarkers(text))
            return false;
        _ = Remove(text);
        return text.Contains("model_catalog_json = " + Quote(catalogPath), StringComparison.Ordinal) && text.Contains("base_url = " + Quote(baseUrl), StringComparison.Ordinal);
    }

    public static string Quote(string value)
    {
        if (value.Any(char.IsControl))
            throw new ArgumentException("Control characters are not permitted in managed TOML values.");
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static string RemoveBlock(string text, string begin, string end)
    {
        var startPattern = "(?m)^" + Regex.Escape(begin) + "\\r?$";
        var endPattern = "(?m)^" + Regex.Escape(end) + "\\r?$";
        if (Regex.Matches(text, startPattern).Count != 1 || Regex.Matches(text, endPattern).Count != 1)
            throw new InvalidOperationException("Incomplete or duplicate managed configuration markers. Restore a backup before editing.");
        var pattern = "(?ms)^" + Regex.Escape(begin) + "\\r?\\n.*?^" + Regex.Escape(end) + "(?:\\r?\\n|$)";
        var matches = Regex.Matches(text, pattern);
        if (matches.Count != 1)
            throw new InvalidOperationException("Malformed managed configuration block. No settings were changed.");
        return text.Remove(matches[0].Index, matches[0].Length);
    }

    [GeneratedRegex("(?im)^[^#\\r\\n]*(?:model_providers\\s*\\.\\s*['\"]?codex_local_bridge|model_provider\\s*=\\s*['\"]codex_local_bridge)")]
    private static partial Regex ProviderReference();

    [GeneratedRegex("(?im)^\\s*['\"]?(?:model_provider|model_catalog_json|openai_base_url)['\"]?\\s*=")]
    private static partial Regex ConflictingOverride();
}

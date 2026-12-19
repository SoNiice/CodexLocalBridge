using System.Text.RegularExpressions;

namespace CodexLocalBridge.Management.Backend;

internal static partial class LlamaHelpParser
{
    private const int MaximumLines = 4000;

    [GeneratedRegex(@"^(?<indent>[ \t]+)(?<flags>--?[\w-]+(?:[ \t]+[A-Z0-9][A-Z0-9._<=>*/:-]*(?=[ \t]{2,}|[ \t]*$))?(?:[ \t]*,[ \t]*--?[\w-]+(?:[ \t]+[A-Z0-9][A-Z0-9._<=>*/:-]*(?=[ \t]{2,}|[ \t]*$))?)*)(?<description>.*)$")]
    private static partial Regex OptionLine();

    [GeneratedRegex(@"\(default(?:s|ed)?:[ \t]*([^)]+)\)")]
    private static partial Regex DefaultText();

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9._<=>*/:-]*$")]
    private static partial Regex PlaceholderToken();

    public static LlamaHelpOption[] Parse(string? help)
    {
        if (string.IsNullOrWhiteSpace(help))
            return [];
        var result = new List<LlamaHelpOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = help.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var index = 0; index < Math.Min(lines.Length, MaximumLines); index++)
        {
            var match = OptionLine().Match(lines[index]);
            if (!match.Success)
                continue;
            var option = ReadOption(match.Groups["flags"].Value, match.Groups["description"].Value);
            if (option is not null && seen.Add(option.Name))
                result.Add(option);
        }
        return [.. result];
    }

    private static LlamaHelpOption? ReadOption(string flags, string description)
    {
        var names = new List<string>();
        var aliases = new List<string>();
        string? placeholder = null;
        foreach (var token in flags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split([' ', '\t'], 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !parts[0].StartsWith('-') || parts[0] is "-" or "--")
                return null;
            if (parts[0].StartsWith("--", StringComparison.Ordinal))
                names.Add(parts[0]);
            else
                aliases.Add(parts[0]);
            if (placeholder is null && parts.Length > 1 && PlaceholderToken().IsMatch(parts[1]))
                placeholder = parts[1];
        }
        var name = names.Count > 0 ? names[0] : aliases.Count > 0 ? aliases[0] : null;
        if (name is null)
            return null;
        var text = description.Trim(' ', '\t');
        var fallback = DefaultText().Match(text);
        var value = fallback.Success ? fallback.Groups[1].Value.Trim() : null;
        aliases.RemoveAll(alias => alias == name);
        return new LlamaHelpOption(name, [.. aliases], placeholder, value, text);
    }
}

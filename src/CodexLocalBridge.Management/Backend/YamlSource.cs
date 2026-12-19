using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using Tokens = YamlDotNet.Core.Tokens;

namespace CodexLocalBridge.Management.Backend;

internal static class YamlSource
{
    public static string NewLine(string text)
    {
        var index = text.IndexOfAny(['\r', '\n']);
        return index >= 0 && text[index] == '\r' ? index + 1 < text.Length && text[index + 1] == '\n' ? "\r\n" : "\r" : "\n";
    }

    public static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    public static string Extract(string text, YamlNode key, YamlNode value, IReadOnlyDictionary<int, int>? flowEnds = null)
    {
        var (start, end) = ValueRange(text, value, flowEnds);
        var indent = ContinuationIndent(text, key, value);
        var source = text[start..end];
        if (indent == 0)
            return source;
        var lines = SplitLines(source);
        return string.Concat(lines.Select((line, index) => index == 0 ? line : RemoveIndent(line, indent)));
    }

    public static string ReplaceValue(string text, YamlNode key, YamlNode value, string fragment, YamlNode replacement)
    {
        var (start, end) = ValueRange(text, value);
        if (start == end)
            throw Unsupported();
        var indent = ContinuationIndent(text, key, value);
        var inline = LineStart(text, start) == LineStart(text, Index(key.Start));
        var lineBreak = NewLine(text);
        var block = IsBlockCollection(replacement);
        var prefix = "";
        if (inline && block)
        {
            indent = Indent(text, Index(key.Start)) + 2;
            prefix = lineBreak + new string(' ', indent);
        }
        if (inline && (block || fragment.Contains('\n') || fragment.Contains('\r')) && !EndsInBreak(text[start..end]) && text[end..NextLine(text, end)].Contains('#'))
            throw Unsupported();
        var rendered = prefix.Length == 0 ? RenderReplacement(text[start..end], fragment, indent) : IndentFragment(fragment, indent);
        if (EndsInBreak(text[start..end]) && !EndsInBreak(rendered))
            rendered += EndingBreak(text[start..end]);
        return Replace(text, start, end, prefix + rendered);
    }

    public static string ReplaceScalar(string text, YamlScalarNode scalar, string replacement)
    {
        var (start, end) = ValueRange(text, scalar);
        return Replace(text, start, end, replacement);
    }

    public static string ReplaceCommand(string text, YamlScalarNode command, Func<string, string> change)
    {
        var (start, end) = ValueRange(text, command);
        if (command.Style is ScalarStyle.Literal or ScalarStyle.Folded)
        {
            start = NextLine(text, start);
            if (start >= end)
                throw Unsupported();
        }
        else if (command.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted)
        {
            if (end - start < 2 || text[start] != text[end - 1])
                throw Unsupported();
            start++;
            end--;
            var body = text[start..end];
            if (body.Contains('\\') || body.Contains('\r') || body.Contains('\n') || body.Contains("''", StringComparison.Ordinal))
                throw Unsupported();
        }
        else if (command.Style != ScalarStyle.Plain)
        {
            throw Unsupported();
        }
        return Replace(text, start, end, change(text[start..end]));
    }

    public static string Insert(string text, YamlMappingNode mapping, string key, string fragment, YamlNode value)
    {
        if (mapping.Children.Count == 0 || !IsBlockCollection(mapping))
            throw Unsupported();
        var first = mapping.Children.First().Key;
        var last = mapping.Children.Last().Value;
        var indent = Indent(text, Index(first.Start));
        var (_, end) = ValueRange(text, last);
        var offset = AfterValueLine(text, end);
        var lineBreak = NewLine(text);
        var prefix = offset > 0 && !IsBreak(text[offset - 1]) ? lineBreak : "";
        var entry = RenderEntry(key, fragment, value, indent, lineBreak);
        var suffix = !EndsInBreak(entry) && (offset < text.Length || EndsInBreak(text)) ? lineBreak : "";
        return Replace(text, offset, offset, prefix + entry + suffix);
    }

    public static string RenderEntry(string key, string fragment, YamlNode value, int indent, string lineBreak)
    {
        var keyText = new string(' ', indent) + JsonSerializer.Serialize(key) + ":";
        if (IsBlockCollection(value))
            return keyText + lineBreak + new string(' ', indent + 2) + IndentFragment(fragment, indent + 2);
        return keyText + " " + IndentFragment(fragment, indent);
    }

    public static string Remove(string text, YamlNode key, YamlNode value)
    {
        var start = LineStart(text, Index(key.Start));
        if (text[start..Index(key.Start)].Any(character => character != ' '))
            throw Unsupported();
        var (_, end) = ValueRange(text, value);
        var finish = AfterValueLine(text, end);
        while (finish > start && IsBreak(text[finish - 1]))
        {
            var previous = finish - 1;
            if (text[previous] == '\n' && previous > start && text[previous - 1] == '\r')
                previous--;
            var previousStart = LineStart(text, previous);
            if (previousStart <= start || !text[previousStart..previous].All(character => character is ' ' or '\t'))
                break;
            finish = previousStart;
        }
        return Replace(text, start, finish, "");
    }

    public static string ScalarText(YamlScalarNode? current, string value, bool numeric = false)
    {
        if (numeric)
            return value;
        if (current?.Style == ScalarStyle.SingleQuoted && !value.Any(char.IsControl))
            return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        if (current?.Style == ScalarStyle.Plain && IsSafePlain(value))
            return value;
        return JsonSerializer.Serialize(value, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static bool IsSafePlain(string value) => value.Length > 0 && value == value.Trim() && !value.Any(char.IsControl) && !"-?:,[]{}#&*!|>'\"%@`".Contains(value[0]) && !value.Contains(": ", StringComparison.Ordinal) && !value.Contains(" #", StringComparison.Ordinal) && !value.EndsWith(':') && !new[] { "true", "false", "null", "yes", "no", "on", "off", "~" }.Contains(value, StringComparer.OrdinalIgnoreCase) && !double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);

    private static (int Start, int End) ValueRange(string text, YamlNode value, IReadOnlyDictionary<int, int>? flowEnds = null)
    {
        var start = Index(value.Start);
        var end = LastEnd(text, value, flowEnds);
        if (start < 0 || end < start || end > text.Length)
            throw Unsupported();
        if (end > start && IsBlock(value))
        {
            var lineStart = LineStart(text, end);
            if (lineStart > start && text[lineStart..end].All(character => character == ' ' || character == '\t'))
                end = lineStart;
        }
        return (start, end);
    }

    private static int LastEnd(string text, YamlNode node, IReadOnlyDictionary<int, int>? flowEnds) => node switch
    {
        YamlMappingNode { Style: MappingStyle.Block, Children.Count: > 0 } mapping => LastEnd(text, mapping.Children.Last().Value, flowEnds),
        YamlSequenceNode { Style: SequenceStyle.Block, Children.Count: > 0 } sequence => LastEnd(text, sequence.Children.Last(), flowEnds),
        YamlMappingNode { Style: MappingStyle.Flow } or YamlSequenceNode { Style: SequenceStyle.Flow } => (flowEnds ?? FlowEnds(text)).TryGetValue(Index(node.Start), out var end) ? end : throw Unsupported(),
        _ => Index(node.End)
    };

    public static IReadOnlyDictionary<int, int> FlowEnds(string text)
    {
        var result = new Dictionary<int, int>();
        var starts = new Stack<int>();
        var scanner = new Scanner(new StringReader(text));
        while (scanner.MoveNext())
        {
            if (scanner.Current is Tokens.FlowMappingStart or Tokens.FlowSequenceStart)
                starts.Push(Index(scanner.Current.Start));
            else if (scanner.Current is Tokens.FlowMappingEnd or Tokens.FlowSequenceEnd)
            {
                if (!starts.TryPop(out var start))
                    throw Unsupported();
                var end = Index(scanner.Current.Start);
                if (end >= text.Length || text[end] is not ('}' or ']'))
                    throw Unsupported();
                result.Add(start, end + 1);
            }
        }
        return result;
    }

    private static bool IsBlock(YamlNode node) => IsBlockCollection(node) || node is YamlScalarNode { Style: ScalarStyle.Folded or ScalarStyle.Literal };

    private static bool IsBlockCollection(YamlNode node) => node is YamlMappingNode { Style: MappingStyle.Block, Children.Count: > 0 } or YamlSequenceNode { Style: SequenceStyle.Block, Children.Count: > 0 };

    private static int ContinuationIndent(string text, YamlNode key, YamlNode value) => LineStart(text, Index(key.Start)) == LineStart(text, Index(value.Start)) ? Indent(text, Index(key.Start)) : Indent(text, Index(value.Start));

    private static int Index(Mark mark) => checked((int)mark.Index);

    private static int Indent(string text, int offset)
    {
        var start = LineStart(text, offset);
        var index = start;
        while (index < text.Length && text[index] == ' ')
            index++;
        return index - start;
    }

    private static int LineStart(string text, int offset)
    {
        while (offset > 0 && !IsBreak(text[offset - 1]))
            offset--;
        return offset;
    }

    private static int NextLine(string text, int offset)
    {
        while (offset < text.Length && !IsBreak(text[offset]))
            offset++;
        if (offset < text.Length && text[offset++] == '\r' && offset < text.Length && text[offset] == '\n')
            offset++;
        return offset;
    }

    private static int AfterValueLine(string text, int end) => end == 0 || IsBreak(text[end - 1]) ? end : NextLine(text, end);

    private static bool IsBreak(char value) => value is '\r' or '\n';

    private static bool EndsInBreak(string value) => value.Length > 0 && IsBreak(value[^1]);

    private static string EndingBreak(string value) => value.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : value[^1].ToString();

    private static string[] SplitLines(string text)
    {
        var lines = new List<string>();
        var offset = 0;
        while (offset < text.Length)
        {
            var end = NextLine(text, offset);
            lines.Add(text[offset..end]);
            offset = end;
        }
        return [.. lines];
    }

    private static string RemoveIndent(string line, int count)
    {
        var index = 0;
        while (index < count && index < line.Length && line[index] == ' ')
            index++;
        return line[index..];
    }

    private static string IndentFragment(string fragment, int indent)
    {
        var lines = SplitLines(fragment);
        return string.Concat(lines.Select((line, index) => IndentLine(line, index, indent)));
    }

    private static string RenderReplacement(string original, string fragment, int indent)
    {
        var raw = SplitLines(original);
        var before = raw.Select((line, index) => index == 0 ? line : RemoveIndent(line, indent)).ToArray();
        var after = SplitLines(fragment);
        var prefix = 0;
        while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix])
            prefix++;
        var oldEnd = before.Length;
        var newEnd = after.Length;
        while (oldEnd > prefix && newEnd > prefix && before[oldEnd - 1] == after[newEnd - 1] && (oldEnd > 1 || newEnd == 1) && (newEnd > 1 || oldEnd == 1))
        {
            oldEnd--;
            newEnd--;
        }
        var result = new System.Text.StringBuilder();
        for (var index = 0; index < after.Length; index++)
        {
            if (index < prefix)
                result.Append(raw[index]);
            else if (index >= newEnd)
                result.Append(raw[oldEnd + index - newEnd]);
            else if (oldEnd - prefix == newEnd - prefix && before[index] == after[index])
                result.Append(raw[index]);
            else
                result.Append(IndentLine(after[index], index, indent));
        }
        return result.ToString();
    }

    private static string IndentLine(string line, int index, int indent) => index == 0 || line.Length == 0 || IsBreak(line[0]) ? line : new string(' ', indent) + line;

    private static string Replace(string text, int start, int end, string replacement) => string.Concat(text.AsSpan(0, start), replacement.AsSpan(), text.AsSpan(end));

    private static InvalidOperationException Unsupported() => new("This source layout cannot be edited safely with visual controls. Edit the YAML source instead.");
}

using System.Globalization;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace CodexLocalBridge.Management.Backend;

internal static class BackendYamlEditor
{
    public const int MaximumBytes = 1024 * 1024;

    public static BackendYamlView Inspect(string text)
    {
        var root = ParseConfiguration(text, out var structured);
        var models = Find(root, "models") as YamlMappingNode;
        if (!structured)
            return new BackendYamlView(false, [], []);

        var flowEnds = YamlSource.FlowEnds(text);
        var sections = root.Children.Where(pair => Key(pair.Key) != "models")
            .Select(pair => new BackendYamlEntry(Key(pair.Key), YamlSource.Extract(text, pair.Key, pair.Value, flowEnds), null, null)).ToArray();
        var entries = models?.Children.Select(pair => ReadModel(text, pair.Key, pair.Value, flowEnds)).ToArray() ?? [];
        return new BackendYamlView(true, sections, entries);
    }

    public static void Validate(string text) => ParseConfiguration(text, out _);

    public static string Apply(string text, BackendYamlEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var root = ParseConfiguration(text, out var structured);
        if (!structured)
            throw new InvalidOperationException("This YAML uses anchors, aliases, explicit tags or non-scalar keys. Use the full YAML editor to preserve its structure.");
        if (edit.Scope is not ("model" or "section") || edit.Operation is not ("upsert" or "remove" or "rename"))
            throw new ArgumentException("Unknown configuration edit.");
        if (string.IsNullOrWhiteSpace(edit.Key) || edit.Key.Length > 512 || edit.Key.Any(char.IsControl))
            throw new ArgumentException("Enter a non-empty configuration key.");
        if (edit.Scope == "section" && edit.Key == "models")
            throw new ArgumentException("Use the model editor or full YAML to change the models section.");

        if (edit.Operation == "rename")
            return Rename(text, root, edit);

        var target = edit.Scope == "model" ? Find(root, "models") as YamlMappingNode : root;
        var existing = target is null ? null : FindKey(target, edit.Key);
        if (edit.Operation == "remove")
        {
            if (existing is null || target is null)
                throw new ArgumentException("The selected configuration no longer exists in this draft.");
            if (ReferenceEquals(root, target) && target.Children.Count == 1)
                throw new ArgumentException("The configuration must retain at least one root setting. Use the YAML source editor to replace it.");
            string result;
            if (target.Children.Count == 1 && edit.Scope == "model")
            {
                var modelsKey = FindKey(root, "models")!;
                result = YamlSource.ReplaceValue(text, modelsKey, target, "{}", new YamlMappingNode());
            }
            else
            {
                result = YamlSource.Remove(text, existing, target.Children[existing]);
            }
            target.Children.Remove(existing);
            return Verify(result, root);
        }

        if (existing is not null && !edit.ReplaceExisting)
            throw new ArgumentException("That key already exists. Select it to edit, or choose another name.");
        var fragment = edit.ValueYaml ?? throw new ArgumentException("Enter YAML for the value.");
        var sameFragment = existing is not null && target is not null && YamlSource.Normalize(YamlSource.Extract(text, existing, target.Children[existing])) == YamlSource.Normalize(fragment);
        var fragmentStructured = true;
        var value = sameFragment ? target!.Children[existing!] : Parse(fragment, out fragmentStructured);
        if (!fragmentStructured || !HasScalarKeys(value))
            throw new ArgumentException("Use the full YAML editor for anchors, aliases, explicit tags or non-scalar keys.");
        if (edit.Scope == "model" && value is not YamlMappingNode)
            throw new ArgumentException("A model definition must be a YAML mapping.");
        if (edit.Scope == "section" && (edit.Parallel.HasValue || edit.ContextSize.HasValue || edit.Fields is not null || edit.Arguments is { Length: > 0 }))
            throw new ArgumentException("Inference arguments apply to model definitions only.");

        if (existing is not null && target is not null)
        {
            var current = target.Children[existing];
            if (!sameFragment)
            {
                text = YamlSource.ReplaceValue(text, existing, current, fragment, value);
                target.Children[existing] = value;
                Verify(text, root);
            }
        }
        else if (edit.Scope == "model" && (target is null || target.Children.Count == 0))
        {
            var newModels = new YamlMappingNode();
            Set(newModels, edit.Key, value);
            var definition = YamlSource.RenderEntry(edit.Key, fragment, value, 0, YamlSource.NewLine(text));
            var modelsNode = Parse(definition, out _);
            if (target is null)
                text = YamlSource.Insert(text, root, "models", definition, modelsNode);
            else
                text = YamlSource.ReplaceValue(text, FindKey(root, "models")!, target, definition, modelsNode);
            Set(root, "models", newModels);
            Verify(text, root);
        }
        else
        {
            text = YamlSource.Insert(text, target!, edit.Key, fragment, value);
            Set(target!, edit.Key, value);
            Verify(text, root);
        }

        if (edit.Scope == "section")
            return text;
        if (edit.Fields is { } fields)
        {
            if (fields.Name is not null)
                text = SetModelField(text, edit.Key, "name", fields.Name);
            if (fields.Proxy is not null)
                text = SetModelField(text, edit.Key, "proxy", fields.Proxy);
            if (fields.Ttl is { } ttl)
                text = SetModelField(text, edit.Key, "ttl", ttl.ToString(CultureInfo.InvariantCulture), numeric: true);
            if (fields.Command is not null)
                text = SetModelField(text, edit.Key, "cmd", fields.Command);
        }
        if (edit.Parallel is { } parallel)
        {
            if (parallel is < 1 or > 64)
                throw new ArgumentException("Parallel slots must be 1–64.");
            text = EditCommand(text, edit.Key, command => LlamaCommandOptions.Replace(command, parallel, "--parallel", "-np"));
        }
        if (edit.ContextSize is { } contextSize)
        {
            if (contextSize is < 1024 or > 2097152)
                throw new ArgumentException("Total context must be 1024–2097152 tokens.");
            text = EditCommand(text, edit.Key, command => LlamaCommandOptions.Replace(command, contextSize, "--ctx-size", "-c"));
        }
        if (edit.Arguments is { } arguments)
        {
            if (arguments.Length > 64)
                throw new ArgumentException("Apply at most 64 argument changes at a time.");
            foreach (var argument in arguments)
                text = EditCommand(text, edit.Key, command => LlamaCommandOptions.Edit(command, argument));
        }
        return text;
    }

    private static string Rename(string text, YamlMappingNode root, BackendYamlEdit edit)
    {
        if (edit.Scope != "model" || string.IsNullOrWhiteSpace(edit.FromKey))
            throw new ArgumentException("Renaming applies to an existing model configuration.");
        var models = Find(root, "models") as YamlMappingNode ?? throw new ArgumentException("The configuration has no models section to rename within.");
        var oldKey = FindKey(models, edit.FromKey) ?? throw new ArgumentException("The selected model does not exist in this draft.");
        if (FindKey(models, edit.Key) is not null)
            throw new ArgumentException("That key already exists. Select it to edit, or choose another name.");
        if (oldKey is not YamlScalarNode { Value: not null } scalar)
            throw new ArgumentException("The model key uses source formatting that cannot be renamed safely.");
        var fragment = YamlSource.ScalarText(scalar, edit.Key);
        var result = YamlSource.ReplaceScalar(text, scalar, fragment);
        var actual = ParseConfiguration(result, out _);
        var actualModels = Find(actual, "models") as YamlMappingNode;
        if (actualModels is null || FindKey(actualModels, edit.Key) is null || FindKey(actualModels, edit.FromKey) is not null)
            throw new InvalidOperationException("The rename would change unrelated YAML values. Use the YAML source editor.");
        return result;
    }

    private static string SetModelField(string text, string modelKey, string field, string value, bool numeric = false)
    {
        var root = ParseConfiguration(text, out _);
        var model = GetModel(root, modelKey);
        var key = FindKey(model, field);
        var current = key is null ? null : model.Children[key] as YamlScalarNode;
        if (key is not null && current is null)
            throw new ArgumentException($"The {field} field is not a scalar. Edit its YAML directly.");
        if (current?.Value == value)
            return text;
        var fragment = YamlSource.ScalarText(current, value, numeric);
        var replacement = Parse(fragment, out _);
        var result = key is null ? YamlSource.Insert(text, model, field, fragment, replacement) : YamlSource.ReplaceValue(text, key, current!, fragment, replacement);
        Set(model, field, replacement);
        return Verify(result, root);
    }

    private static string EditCommand(string text, string modelKey, Func<string, string> change)
    {
        var root = ParseConfiguration(text, out _);
        var model = GetModel(root, modelKey);
        if (Find(model, "cmd") is not YamlScalarNode { Value: not null } command)
            throw new ArgumentException("The model needs a literal cmd value to change inference arguments.");
        var expected = change(command.Value);
        if (expected == command.Value)
            return text;
        var result = YamlSource.ReplaceCommand(text, command, change);
        var actualRoot = ParseConfiguration(result, out _);
        var actual = Scalar(GetModel(actualRoot, modelKey), "cmd");
        if (actual is null || !LlamaCommandOptions.Equivalent(expected, actual))
            throw new InvalidOperationException("The command uses source formatting that cannot be changed safely. Edit cmd in the YAML source.");
        Set(model, "cmd", new YamlScalarNode(actual) { Style = command.Style });
        return Verify(result, root);
    }

    private static YamlMappingNode GetModel(YamlMappingNode root, string key) => Find(root, "models") is YamlMappingNode models && Find(models, key) is YamlMappingNode model ? model : throw new ArgumentException("The selected model does not exist.");

    private static string Verify(string text, YamlMappingNode expected)
    {
        var actual = ParseConfiguration(text, out _);
        if (!Equivalent(expected, actual))
            throw new InvalidOperationException("The edit would change unrelated YAML values or scalar semantics. Use the YAML source editor for this layout.");
        return text;
    }

    private static bool Equivalent(YamlNode left, YamlNode right)
    {
        if (left is YamlScalarNode scalar && right is YamlScalarNode otherScalar)
            return scalar.Value == otherScalar.Value && scalar.Style == otherScalar.Style;
        if (left is YamlSequenceNode sequence && right is YamlSequenceNode otherSequence)
            return sequence.Children.Count == otherSequence.Children.Count && sequence.Children.Zip(otherSequence.Children).All(pair => Equivalent(pair.First, pair.Second));
        if (left is YamlMappingNode mapping && right is YamlMappingNode otherMapping)
            return mapping.Children.Count == otherMapping.Children.Count && mapping.Children.All(pair => Find(otherMapping, Key(pair.Key)) is { } value && Equivalent(pair.Value, value));
        return false;
    }

    private static BackendYamlEntry ReadModel(string text, YamlNode key, YamlNode node, IReadOnlyDictionary<int, int> flowEnds)
    {
        BackendModelFields? fields = null;
        if (node is YamlMappingNode mapping)
        {
            var ttl = int.TryParse(Scalar(mapping, "ttl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : (int?)null;
            fields = new BackendModelFields(Scalar(mapping, "name"), Scalar(mapping, "proxy"), ttl, Scalar(mapping, "cmd"));
        }
        return new BackendYamlEntry(Key(key), YamlSource.Extract(text, key, node, flowEnds), LlamaCommandOptions.Read(fields?.Command, "--parallel", "-np"), LlamaCommandOptions.Read(fields?.Command, "--ctx-size", "-c"), fields, LlamaCommandOptions.Describe(fields?.Command));
    }

    private static YamlMappingNode ParseConfiguration(string text, out bool structured)
    {
        if (Parse(text, out structured) is not YamlMappingNode root)
            throw new ArgumentException("llama-swap configuration must contain one YAML mapping.");
        structured &= HasScalarKeys(root) && root.Style == MappingStyle.Block;
        if (Find(root, "models") is YamlMappingNode { Style: MappingStyle.Flow, Children.Count: > 0 })
            structured = false;
        if (Find(root, "models") is { } models && models is not YamlMappingNode)
            throw new ArgumentException("The models section must be a YAML mapping.");
        return root;
    }

    private static YamlNode Parse(string text, out bool structured)
    {
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > MaximumBytes)
            throw new ArgumentException("Enter YAML no larger than 1 MiB.");

        try
        {
            structured = !text.Split('\n').Any(line => line.StartsWith('%'));
            var parser = new Parser(new StringReader(text));
            var depth = 0;
            var events = 0;
            while (parser.MoveNext())
            {
                if (++events > 100000)
                    throw new ArgumentException("The YAML contains too many nodes.");
                if (parser.Current is MappingStart or SequenceStart)
                {
                    if (++depth > 64)
                        throw new ArgumentException("The YAML is nested too deeply.");
                }
                else if (parser.Current is MappingEnd or SequenceEnd)
                {
                    depth--;
                }
                if (parser.Current is AnchorAlias || parser.Current is NodeEvent node && (!node.Anchor.IsEmpty || !node.Tag.IsEmpty))
                    structured = false;
            }
            var stream = new YamlStream { MaxDepth = 64 };
            stream.Load(new StringReader(text));
            if (stream.Documents.Count != 1)
                throw new ArgumentException("Expected exactly one YAML document.");
            var root = stream.Documents[0].RootNode;
            RejectDuplicateKeys(root);
            return root;
        }
        catch (YamlException exception)
        {
            throw new ArgumentException($"Invalid YAML near line {exception.Start.Line}, column {exception.Start.Column}.", exception);
        }
    }

    private static void RejectDuplicateKeys(YamlNode root)
    {
        var pending = new Stack<YamlNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (node is YamlMappingNode mapping)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in mapping.Children)
                {
                    if (pair.Key is YamlScalarNode { Value: { } name } && !seen.Add(name))
                        throw new ArgumentException($"Duplicate key '{name}' at line {pair.Key.Start.Line + 1}, column {pair.Key.Start.Column + 1}. Every key must be unique within its mapping.");
                    pending.Push(pair.Value);
                }
            }
            else if (node is YamlSequenceNode sequence)
            {
                foreach (var child in sequence.Children)
                    pending.Push(child);
            }
        }
    }

    private static bool HasScalarKeys(YamlNode root)
    {
        var pending = new Stack<YamlNode>();
        var seen = new HashSet<YamlNode>(ReferenceEqualityComparer.Instance);
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node))
                continue;
            if (node is YamlMappingNode mapping)
            {
                if (mapping.Children.Keys.Any(key => key is not YamlScalarNode { Value: not null }))
                    return false;
                foreach (var value in mapping.Children.Values)
                    pending.Push(value);
            }
            else if (node is YamlSequenceNode sequence)
            {
                foreach (var value in sequence.Children)
                    pending.Push(value);
            }
        }
        return true;
    }

    private static string? Scalar(YamlMappingNode mapping, string key) => (Find(mapping, key) as YamlScalarNode)?.Value;

    private static string Key(YamlNode key) => ((YamlScalarNode)key).Value!;

    private static YamlNode? FindKey(YamlMappingNode mapping, string key) => mapping.Children.Keys.FirstOrDefault(node => node is YamlScalarNode scalar && scalar.Value == key);

    private static YamlNode? Find(YamlMappingNode mapping, string key) => FindKey(mapping, key) is { } node ? mapping.Children[node] : null;

    private static void Set(YamlMappingNode mapping, string key, YamlNode value)
    {
        if (FindKey(mapping, key) is { } existing)
            mapping.Children[existing] = value;
        else
            mapping.Add(new YamlScalarNode(key) { Style = ScalarStyle.DoubleQuoted }, value);
    }

}

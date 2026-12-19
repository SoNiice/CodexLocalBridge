using System.Globalization;

namespace CodexLocalBridge.Management.Backend;

internal static class LlamaCommandOptions
{
    public static int? Read(string? command, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        try
        {
            return Locate(command, names).Value;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static string Replace(string command, int value, params string[] names)
    {
        var option = Locate(command, names);
        return command[..option.Start] + value.ToString(CultureInfo.InvariantCulture) + command[(option.Start + option.Length)..];
    }

    private static readonly (string Name, string[] Aliases, string Label, string Category, string Kind, string Description)[] _known =
    [
        ("--ctx-size", ["-c"], "Context size", "Context & inference", "value", "Total context allocation. Actual per-slot capacity depends on the runtime and KV cache mode."),
        ("--parallel", ["-np"], "Parallel slots", "Context & inference", "value", "Number of concurrent inference slots."),
        ("--batch-size", ["-b"], "Logical batch size", "Batch processing", "value", "Maximum logical prompt batch."),
        ("--ubatch-size", ["-ub"], "Physical batch size", "Batch processing", "value", "Maximum physical microbatch."),
        ("--flash-attn", ["-fa"], "Flash attention", "Context & inference", "value", "Attention implementation, commonly auto, on or off."),
        ("--cont-batching", ["-cb"], "Continuous batching", "Context & inference", "switch", "Explicit continuous batching switch."),
        ("--n-gpu-layers", ["-ngl", "--gpu-layers"], "GPU layers", "GPU & memory", "value", "Number of layers to offload, or auto on supported builds."),
        ("--device", [], "Device", "GPU & memory", "value", "Target device identifier, for example CUDA0."),
        ("--cpu-moe", [], "CPU MoE", "MoE & expert caching", "switch", "Keep MoE experts on the CPU."),
        ("--n-cpu-moe", ["-ncmoe"], "CPU MoE layers", "MoE & expert caching", "value", "Number of MoE layers to keep on the CPU."),
        ("--moe-cache-mib", [], "MoE cache (MiB)", "MoE & expert caching", "value", "Expert cache budget on builds supporting this option."),
        ("--moe-cache-cpu-share", [], "MoE CPU cache share", "MoE & expert caching", "value", "CPU share of the expert cache on supported builds."),
        ("--fit", [], "Automatic fit", "GPU & memory", "value", "Automatic model fitting mode on supported builds."),
        ("--fit-target", [], "Fit reserve (MiB)", "GPU & memory", "value", "Target device memory reserve."),
        ("--lazy-mode", [], "Lazy mode", "GPU & memory", "value", "Lazy loading policy on supported builds."),
        ("--cache-type-k", ["-ctk"], "KV cache K type", "KV cache", "value", "Key cache quantization."),
        ("--cache-type-v", ["-ctv"], "KV cache V type", "KV cache", "value", "Value cache quantization."),
        ("--threads", ["-t"], "CPU threads", "CPU & threading", "value", "Generation thread count."),
        ("--threads-batch", ["-tb"], "Batch threads", "CPU & threading", "value", "Prompt processing thread count."),
        ("--threads-http", [], "HTTP threads", "CPU & threading", "value", "HTTP worker thread count."),
        ("--temp", [], "Temperature", "Sampling & reasoning", "value", "Default sampling temperature."),
        ("--top-k", [], "Top K", "Sampling & reasoning", "value", "Default top-k sampling."),
        ("--top-p", [], "Top P", "Sampling & reasoning", "value", "Default nucleus sampling probability."),
        ("--min-p", [], "Min P", "Sampling & reasoning", "value", "Default minimum probability."),
        ("--repeat-penalty", [], "Repeat penalty", "Sampling & reasoning", "value", "Default repetition penalty."),
        ("--jinja", [], "Jinja templates", "Sampling & reasoning", "switch", "Enable Jinja chat templates."),
        ("--reasoning-format", [], "Reasoning format", "Sampling & reasoning", "value", "llama-swap reasoning output format, if supported."),
        ("--reasoning-budget", [], "Reasoning budget", "Sampling & reasoning", "value", "Reasoning token budget, if supported.")
    ];

    public static LlamaArgumentInfo[] Describe(string? command)
    {
        List<(int Start, int Length)> tokens;
        try
        {
            tokens = Tokenize(command ?? "");
        }
        catch (ArgumentException)
        {
            return [];
        }
        var raw = tokens.Select(token => command!.Substring(token.Start, token.Length)).ToArray();
        var result = new List<LlamaArgumentInfo>();
        foreach (var option in _known)
        {
            var matches = raw.Select((token, index) => (Token: token, Index: index, Name: token.Split('=', 2)[0]))
                .Where(token => token.Name == option.Name || option.Aliases.Contains(token.Name, StringComparer.Ordinal)).ToArray();
            if (matches.Length == 0)
            {
                result.Add(new LlamaArgumentInfo(option.Name, option.Name, option.Label, option.Category, option.Kind, null, false, true, option.Description));
                continue;
            }
            var match = matches[0];
            var separator = match.Token.IndexOf('=');
            string? value = null;
            if (option.Kind == "value")
                value = separator >= 0 ? match.Token[(separator + 1)..] : match.Index + 1 < raw.Length ? raw[match.Index + 1] : null;
            var editable = matches.Length == 1 && (option.Kind == "switch" ? separator < 0 : IsSimpleValue(value));
            result.Add(new LlamaArgumentInfo(option.Name, match.Name, option.Label, option.Category, option.Kind, value, true, editable, option.Description));
        }
        return [.. result];
    }

    public static bool IsPresetOption(LlamaPresetOption option) => _known.Any(known => known.Name == option.Name && known.Kind == option.Kind && (known.Kind == "switch" ? option.Value is null : IsSimpleValue(option.Value)));

    public static string Executable(string? command)
    {
        var tokens = Tokenize(command ?? "");
        if (tokens.Count == 0)
            throw new ArgumentException("The selected model has no launch command.");
        var first = tokens[0];
        var executable = command!.Substring(first.Start, first.Length);
        if (executable.Length >= 2 && (executable[0] is '\'' or '"') && executable[0] == executable[^1])
            executable = executable[1..^1];
        if (!Path.IsPathFullyQualified(executable) || executable.StartsWith(@"\\", StringComparison.Ordinal) || !new[] { "llama-server.exe", "llama-server" }.Contains(Path.GetFileName(executable), StringComparer.OrdinalIgnoreCase) || !File.Exists(executable))
            throw new ArgumentException("Argument discovery requires an existing absolute local llama-server executable in the saved model command. Relative paths and macros can be edited in YAML or inspected manually.");
        return executable;
    }

    public static bool Equivalent(string left, string right) => Tokenize(left).Select(token => left.Substring(token.Start, token.Length)).SequenceEqual(Tokenize(right).Select(token => right.Substring(token.Start, token.Length)), StringComparer.Ordinal);

    public static string Edit(string command, LlamaArgumentEdit edit)
    {
        if (string.IsNullOrEmpty(edit.Name) || edit.Name.Length > 96 || edit.Name[0] != '-' || !edit.Name.TrimStart('-').Any(char.IsAsciiLetterOrDigit) || edit.Name.TrimStart('-').Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')) || edit.Name.StartsWith("---", StringComparison.Ordinal))
            throw new ArgumentException("Enter a valid llama.cpp option name, such as --threads.");
        if (edit.Operation is not ("replace" or "add-value" or "add-switch" or "remove-value" or "remove-switch"))
            throw new ArgumentException("Select a valid argument operation.");
        var needsValue = edit.Operation is "replace" or "add-value";
        if (needsValue && !IsSimpleValue(edit.Value))
            throw new ArgumentException("Enter one unquoted argument value. Use the model YAML for paths with spaces, quoted strings, macros or compound values.");
        var known = _known.FirstOrDefault(option => option.Name == edit.Name || option.Aliases.Contains(edit.Name, StringComparer.Ordinal));
        var canonical = known.Name ?? edit.Name;
        var aliases = known.Aliases ?? [];
        if (needsValue && (canonical is "--parallel" or "--ctx-size"))
        {
            if (!int.TryParse(edit.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || (canonical == "--parallel" ? number is < 1 or > 64 : number is < 1024 or > 2097152))
                throw new ArgumentException(canonical == "--parallel" ? "Parallel slots must be 1–64." : "Total context must be 1024–2097152 tokens.");
        }
        var tokens = Tokenize(command);
        var matches = tokens.Select((token, index) => (token, index)).Where(item =>
        {
            var raw = command.Substring(item.token.Start, item.token.Length);
            var name = raw.Split('=', 2)[0];
            return name == canonical || aliases.Contains(name, StringComparer.Ordinal);
        }).ToArray();
        if (matches.Length > 1)
            throw new ArgumentException($"Multiple {edit.Name} options found. Edit cmd manually.");
        if (edit.Operation is "add-value" or "add-switch")
        {
            if (matches.Length != 0)
                throw new ArgumentException($"{edit.Name} already exists. Replace or remove it instead.");
            if (tokens.Count == 0)
                throw new ArgumentException("Enter a launch command first.");
            var end = tokens[^1].Start + tokens[^1].Length;
            return command.Insert(end, " " + edit.Name + (needsValue ? " " + edit.Value : ""));
        }
        if (matches.Length != 1)
            throw new ArgumentException($"No explicit {edit.Name} option was found.");
        var (token, index) = matches[0];
        var rawToken = command.Substring(token.Start, token.Length);
        var separator = rawToken.IndexOf('=');
        if (edit.Operation == "remove-switch")
        {
            if (separator >= 0)
                throw new ArgumentException("This option has an explicit value. Use Remove option and value.");
            return Remove(command, token.Start, token.Start + token.Length);
        }
        var start = separator >= 0 ? token.Start + separator + 1 : index + 1 < tokens.Count ? tokens[index + 1].Start : command.Length;
        var length = separator >= 0 ? token.Length - separator - 1 : index + 1 < tokens.Count ? tokens[index + 1].Length : 0;
        var current = command.Substring(start, length);
        if (length == 0 || current.StartsWith("--", StringComparison.Ordinal) || (current.StartsWith('-') && current.Length > 1 && char.IsAsciiLetter(current[1])))
            throw new ArgumentException($"{edit.Name} does not have an explicit value. Use the switch operation or edit cmd manually.");
        if (edit.Operation == "remove-value")
            return Remove(command, token.Start, start + length);
        if (!IsSimpleValue(current))
            throw new ArgumentException("The existing value is quoted, contains a macro or has a complex syntax. Edit cmd manually.");
        return command[..start] + edit.Value + command[(start + length)..];
    }

    private static bool IsSimpleValue(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 1024 && value.All(character => char.IsAsciiLetterOrDigit(character) || "._:/,+=@%-".Contains(character)) && !value.StartsWith("--", StringComparison.Ordinal) && !(value.StartsWith('-') && value.Length > 1 && char.IsAsciiLetter(value[1]));

    private static string Remove(string command, int start, int end)
    {
        if (end < command.Length && command[end] is ' ' or '\t')
            end++;
        else if (start > 0 && command[start - 1] is ' ' or '\t')
            start--;
        return command.Remove(start, end - start);
    }

    private static (int Start, int Length, int Value) Locate(string command, string[] names)
    {
        var tokens = Tokenize(command);
        (int Start, int Length, int Value)? match = null;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var raw = command.Substring(token.Start, token.Length);
            var separator = raw.IndexOf('=');
            var name = separator < 0 ? raw : raw[..separator];
            if (!names.Contains(name, StringComparer.Ordinal))
                continue;
            if (match.HasValue)
                throw new ArgumentException($"Multiple {names[0]} options found. Edit cmd manually.");

            var start = separator < 0 ? index + 1 < tokens.Count ? tokens[index + 1].Start : command.Length : token.Start + separator + 1;
            var length = separator < 0 ? index + 1 < tokens.Count ? tokens[index + 1].Length : 0 : token.Length - separator - 1;
            if (!int.TryParse(command.AsSpan(start, length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                throw new ArgumentException($"The {names[0]} value is not a literal integer. Edit cmd manually.");
            match = (start, length, value);
        }
        return match ?? throw new ArgumentException($"No explicit {names[0]} option found. Add it to cmd manually rather than overriding macros or implicit defaults.");
    }

    private static List<(int Start, int Length)> Tokenize(string command)
    {
        var tokens = new List<(int Start, int Length)>();
        var index = 0;
        while (index < command.Length)
        {
            if (char.IsWhiteSpace(command[index]))
            {
                index++;
                continue;
            }
            var start = index;
            var quote = '\0';
            while (index < command.Length)
            {
                var current = command[index];
                if (quote == '\0' && char.IsWhiteSpace(current))
                    break;
                if (current == '\\' && index + 1 < command.Length && (command[index + 1] is '\'' or '"'))
                {
                    index += 2;
                    continue;
                }
                if (current is '\'' or '"')
                {
                    if (quote == '\0')
                        quote = current;
                    else if (quote == current)
                        quote = '\0';
                }
                index++;
            }
            if (quote != '\0')
                throw new ArgumentException("The launch command contains an unclosed quote. Edit cmd manually.");
            tokens.Add((start, index - start));
        }
        return tokens;
    }
}

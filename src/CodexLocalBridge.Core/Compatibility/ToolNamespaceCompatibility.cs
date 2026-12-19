using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;

// A per-request, local-only adapter. Codex remains the sole tool executor.
// Aliases are deterministic for history, and only currently offered functions can be restored.
namespace CodexLocalBridge.Core.Compatibility;

internal sealed class ToolNamespaceCompatibility
{
    private readonly string _mode;
    private readonly string _profile;

    public ToolNamespaceCompatibility(string mode = "All", string profile = "Full")
    {
        ValidateSettings(mode, profile);
        _mode = mode;
        _profile = profile;
    }

    internal static void ValidateSettings(string mode, string profile)
    {
        if (mode is not ("All" or "GoalsOnly" or "Disabled"))
            throw new ArgumentOutOfRangeException(nameof(mode), "NamespaceMode must be All, GoalsOnly or Disabled.");
        if (profile is not ("Full" or "Coding" or "Development"))
            throw new ArgumentOutOfRangeException(nameof(profile), "ToolProfile must be Full, Coding or Development.");
    }
    private const string GoalNamespace = "goals";
    private static readonly HashSet<string> _goalFunctions = new(StringComparer.Ordinal) { "create_goal", "get_goal", "update_goal" };
    private static readonly HashSet<string> _codingNamespaces = new(StringComparer.Ordinal) { "goals", "message_user", "multi_agent_v1" };
    private static readonly JsonSerializerOptions _jsonOptions = new() { MaxDepth = 256 };
    private static readonly UTF8Encoding _utf8 = new(false, true);
    private const int MaxResponseBytes = BridgeLimits.ResponseBytes;
    private readonly Dictionary<string, (string Namespace, string Name)> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Namespace, string Name)> _restoredCallIds = new(StringComparer.Ordinal);
    public int Count => _active.Count;
    public int FilteredCount
    {
        get; private set;
    }
    public int RestoredCallCount => _restoredCallIds.Count;
    public InferenceMetrics? ReportedMetrics
    {
        get; private set;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool IsGoal(string ns, string name) => ns == GoalNamespace && _goalFunctions.Contains(name);
    private bool Supported(string ns, string name) => _mode == "All" || (_mode == "GoalsOnly" && IsGoal(ns, name));
    private bool Allowed(string ns) => _profile == "Full" || _codingNamespaces.Contains(ns) || (_profile == "Development" && ns == "mcp__codex_apps__github");
    private static string SafePart(string s, int max) => new string(s.Take(max).Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
    internal static string Alias(string ns, string name)
    {
        if (IsGoal(ns, name))
            return ns + "__" + name;
        var identity = JsonSerializer.Serialize(new[] { ns, name });
        var digest = Convert.ToHexString(SHA256.HashData(_utf8.GetBytes(identity)))[..16].ToLowerInvariant();
        return "ns_" + SafePart(name, 26) + "__" + SafePart(ns, 15) + "_" + digest;
    }

    // A request owns the adapter and the mutable JSON object. If validation throws,
    // discard BOTH; partially adapted JSON must never be forwarded. Do not reuse the adapter.
    public bool Adapt(JsonObject root, Action<string>? diagnostic = null)
    {
        if (_mode == "Disabled")
            return false;
        bool changed = false;
        int filtered = 0;
        var nativeNames = new HashSet<string>(StringComparer.Ordinal);
        var identities = new Dictionary<string, (string Namespace, string Name)>(StringComparer.Ordinal);
        var changedGroups = new HashSet<string>(StringComparer.Ordinal);
        void Register(string alias, string ns, string name)
        {
            if (nativeNames.Contains(alias) || (identities.TryGetValue(alias, out var previous) && previous != (ns, name)))
                throw new JsonException("Namespace alias collision.");
            identities[alias] = (ns, name);
        }
        if (root["tools"] is JsonArray tools)
        {
            foreach (var t in tools.OfType<JsonObject>())
            {
                if (Text(t["type"]) != "namespace" && Text(t["name"]) is string name)
                    nativeNames.Add(name);
            }
            for (int i = 0; i < tools.Count; i++)
            {
                if (tools[i] is not JsonObject group || Text(group["type"]) != "namespace" || Text(group["name"]) is not string ns || group["tools"] is not JsonArray children)
                    continue;
                if (!Allowed(ns))
                {
                    filtered++;
                    changedGroups.Add(ns);
                    tools.RemoveAt(i--);
                    changed = true;
                    continue;
                }
                var flattened = new List<JsonObject>();
                var remaining = new JsonArray();
                foreach (var child in children)
                {
                    if (child is not JsonObject fn || Text(fn["type"]) != "function" || Text(fn["name"]) is not string name || string.IsNullOrWhiteSpace(name) || !Supported(ns, name))
                    {
                        remaining.Add(child?.DeepClone());
                        continue;
                    }
                    string alias = Alias(ns, name);
                    Register(alias, ns, name);
                    if (!_active.TryAdd(alias, (ns, name)))
                        throw new JsonException("Duplicate namespaced function.");
                    var copy = (JsonObject)fn.DeepClone();
                    copy["name"] = alias;
                    copy.Remove("namespace");
                    var description = Text(copy["description"]) ?? "";
                    var groupDescription = Text(group["description"]);
                    copy["description"] = description + "\nCodex tool " + ns + "." + name + " is exposed as " + alias + "." +
                        (string.IsNullOrWhiteSpace(groupDescription) ? "" : "\nNamespace description: " + groupDescription);
                    flattened.Add(copy);
                }
                if (flattened.Count == 0)
                    continue;
                changedGroups.Add(ns);
                var remainder = remaining.Count == 0 ? null : (JsonObject)group.DeepClone();
                if (remainder is not null)
                    remainder["tools"] = remaining;
                tools.RemoveAt(i);
                foreach (var tool in flattened)
                    tools.Insert(i++, tool);
                if (remainder is not null)
                    tools.Insert(i++, remainder);
                i--;
                changed = true;
            }
        }
        if (root["input"] is JsonArray input)
        {
            foreach (var item in input.OfType<JsonObject>())
            {
                if (Text(item["type"]) != "function_call" || Text(item["namespace"]) is not string ns || Text(item["name"]) is not string name || !Supported(ns, name))
                    continue;
                string alias = Alias(ns, name);
                Register(alias, ns, name);
                item["name"] = alias;
                item.Remove("namespace");
                changed = true;
            }
        }
        bool AdaptChoice(JsonObject choice)
        {
            if (Text(choice["type"]) == "namespace" && Text(choice["name"]) is string group && (changedGroups.Contains(group) || !Allowed(group)))
                throw new JsonException("Namespace-wide tool_choice cannot be translated without broadening it.");
            if (Text(choice["namespace"]) is not string ns || Text(choice["name"]) is not string name)
                return false;
            if (!Allowed(ns))
                throw new JsonException("Selected tool excluded by local profile.");
            if (!Supported(ns, name))
                return false;
            if (Text(choice["type"]) != "function" || !_active.ContainsKey(Alias(ns, name)))
                throw new JsonException("Selected namespaced function is not offered.");
            choice["name"] = Alias(ns, name);
            choice.Remove("namespace");
            return true;
        }
        if (root["tool_choice"] is JsonObject choice)
        {
            changed |= AdaptChoice(choice);
            if (Text(choice["type"]) == "allowed_tools" && choice["tools"] is JsonArray choices)
                foreach (var item in choices.OfType<JsonObject>())
                    changed |= AdaptChoice(item);
        }
        if (filtered > 0 && root["tools"] is JsonArray { Count: 0 } && Text(root["tool_choice"]) == "required")
            throw new JsonException("Profile removed all required tools.");
        FilteredCount = filtered;
        if (_active.Count > 0 || filtered > 0)
            diagnostic?.Invoke($"Tool namespace: flattened {_active.Count} currently offered functions; filtered {filtered} namespaces; profile={_profile}; mode={_mode}");
        return changed;
    }

    private bool RestoreName(JsonObject call, Action<string>? diagnostic)
    {
        if (Text(call["name"]) is not string name || !_active.TryGetValue(name, out var original))
            return false;
        if (call["namespace"] is not null && (Text(call["namespace"]) is not string ns || (ns.Length > 0 && ns != original.Namespace)))
            throw new JsonException("Conflicting namespace on tool alias.");
        if (Text(call["call_id"]) is string id && id.Length > 0)
        {
            if (_restoredCallIds.TryGetValue(id, out var previous))
            {
                if (previous != original)
                    throw new JsonException("Conflicting function identity for tool call ID.");
            }
            else
            {
                _restoredCallIds.Add(id, original);
                diagnostic?.Invoke($"Tool namespace: restored {original.Namespace}.{original.Name}");
            }
        }
        call["name"] = original.Name;
        call["namespace"] = original.Namespace;
        return true;
    }

    private bool RestoreItem(JsonNode? item, Action<string>? diagnostic) => item is JsonObject o && Text(o["type"]) == "function_call" && RestoreName(o, diagnostic);

    private bool RestoreOutput(JsonObject response, Action<string>? diagnostic)
    {
        bool changed = false;
        if (response["output"] is JsonArray items)
            foreach (var item in items)
                changed |= RestoreItem(item, diagnostic);
        return changed;
    }

    // Only structured Responses fields are rewritten, never arbitrary text or argument strings.
    public string RestoreJson(string payload, Action<string>? diagnostic = null)
    {
        ReportedMetrics = InferenceMetrics.TryRead(payload) ?? ReportedMetrics;
        if (_active.Count == 0 || (!payload.Contains("goals__", StringComparison.Ordinal) && !payload.Contains("ns_", StringComparison.Ordinal) && !payload.Contains("\\u", StringComparison.Ordinal)))
            return payload;
        if (JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions { MaxDepth = 256 }) is not JsonObject root)
            return payload;
        bool changed = false;
        string? type = Text(root["type"]);
        if (type is "response.output_item.added" or "response.output_item.done")
            changed |= RestoreItem(root["item"], diagnostic);
        // Standard deltas usually have only item_id and delta, not a name. Keep the
        // optional identity rewrite for upstream variants that explicitly supply a name.
        if (type is "response.function_call_arguments.done" or "response.function_call_arguments.delta")
            changed |= RestoreName(root, diagnostic);
        if (Text(root["object"]) == "response")
            changed |= RestoreOutput(root, diagnostic);
        if (type?.StartsWith("response.", StringComparison.Ordinal) == true && root["response"] is JsonObject response)
            changed |= RestoreOutput(response, diagnostic);
        return changed ? root.ToJsonString(_jsonOptions) : payload;
    }

    // SSE is framed by blank lines, not network chunks. Preserve event/id/retry/comment lines,
    // multiline data semantics, [DONE], order and all argument deltas. Only changed data is serialized.
    internal string RestoreFrame(List<string> lines, bool terminated, Action<string>? diagnostic = null)
    {
        var data = lines.Where(l => l == "data" || l.StartsWith("data:", StringComparison.Ordinal)).ToArray();
        var ending = terminated ? "\n\n" : "\n";
        if (data.Length == 0)
            return string.Join("\n", lines) + ending;
        string payload = string.Join("\n", data.Select(l => l == "data" ? "" : l.Length > 5 && l[5] == ' ' ? l[6..] : l[5..]));
        if (payload == "[DONE]" || string.IsNullOrWhiteSpace(payload))
            return string.Join("\n", lines) + ending;
        var updated = RestoreJson(payload, diagnostic);
        if (updated == payload)
            return string.Join("\n", lines) + ending;
        var result = new List<string>();
        bool written = false;
        foreach (var line in lines)
        {
            if (line == "data" || line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (!written)
                {
                    result.Add("data: " + updated);
                    written = true;
                }
            }
            else
                result.Add(line);
        }
        return string.Join("\n", result) + ending;
    }

    public async Task<long> CopySseAsync(Stream source, Stream destination, CancellationTokenSource firstByte, CancellationToken ct, Action onFirst, Action<string>? diagnostic = null, int maxFrameBytes = MaxResponseBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        // Bound raw UTF-8 bytes BEFORE decoding a line. Count CR, LF and CRLF exactly,
        // including split terminators and blank separators. No unbounded ReadLineAsync.
        using var line = new MemoryStream();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(BridgeLimits.BufferBytes);
        var lines = new List<string>();
        long written = 0;
        int frameBytes = 0;
        bool started = false, pendingCr = false, firstLine = true;

        void CountBytes(int count)
        {
            if (count > maxFrameBytes - frameBytes)
                throw new IOException("Oversized SSE event.");
            frameBytes += count;
        }

        async Task Emit(bool terminated)
        {
            if (lines.Count == 0)
                return;
            string frame = RestoreFrame(lines, terminated, diagnostic);
            if (_utf8.GetByteCount(frame) > maxFrameBytes)
                throw new IOException("Oversized translated SSE event.");
            byte[] bytes = _utf8.GetBytes(frame);
            await destination.WriteAsync(bytes.AsMemory(), ct);
            await destination.FlushAsync(ct);
            written += bytes.LongLength;
            lines.Clear();
        }

        async Task EndLine()
        {
            string text = line.Length == 0 ? "" : _utf8.GetString(line.GetBuffer(), 0, checked((int)line.Length));
            if (firstLine)
            {
                firstLine = false;
                if (text.StartsWith('\uFEFF'))
                    text = text[1..];
            }
            line.SetLength(0);
            line.Position = 0;
            if (line.Capacity > 1024 * 1024)
                line.Capacity = 0;
            if (text.Length == 0)
            {
                await Emit(true);
                frameBytes = 0;
            }
            else
                lines.Add(text);
        }

        try
        {
            while (true)
            {
                int n = await source.ReadAsync(chunk.AsMemory(0, BridgeLimits.BufferBytes), started ? ct : firstByte.Token);
                if (n == 0)
                    break;
                if (!started)
                {
                    started = true;
                    firstByte.CancelAfter(Timeout.InfiniteTimeSpan);
                    onFirst();
                }
                int i = 0;
                while (i < n)
                {
                    if (pendingCr)
                    {
                        pendingCr = false;
                        if (chunk[i] == 10)
                        {
                            CountBytes(1);
                            i++;
                            await EndLine();
                            continue;
                        }
                        await EndLine();
                    }
                    int start = i;
                    while (i < n && chunk[i] != 10 && chunk[i] != 13)
                        i++;
                    int length = i - start;
                    if (length > 0)
                    {
                        CountBytes(length);
                        long needed = line.Length + length;
                        if (needed > line.Capacity)
                            line.Capacity = (int)Math.Min(maxFrameBytes, Math.Max(needed, Math.Max(BridgeLimits.BufferBytes, (long)line.Capacity * 2)));
                        line.Write(chunk, start, length);
                    }
                    if (i == n)
                        continue;
                    byte terminator = chunk[i++];
                    CountBytes(1);
                    if (terminator == 13)
                        pendingCr = true;
                    else
                        await EndLine();
                }
            }
            if (pendingCr || line.Length > 0)
                await EndLine();
            await Emit(false);
            return written;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    public async Task<long> CopyJsonAsync(Stream source, Stream destination, CancellationTokenSource firstByte, CancellationToken ct, Action onFirst, Action<string>? diagnostic = null)
    {
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(BridgeLimits.BufferBytes);
        bool started = false;
        try
        {
            while (true)
            {
                int n = await source.ReadAsync(chunk.AsMemory(0, BridgeLimits.BufferBytes), started ? ct : firstByte.Token);
                if (n == 0)
                    break;
                if (!started)
                {
                    started = true;
                    firstByte.CancelAfter(Timeout.InfiniteTimeSpan);
                    onFirst();
                }
                if (buffer.Length + n > MaxResponseBytes)
                    throw new IOException("Oversized JSON response.");
                buffer.Write(chunk, 0, n);
            }
            if (!started)
                return 0;
            var text = _utf8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
            string restored = RestoreJson(text, diagnostic);
            if (_utf8.GetByteCount(restored) > MaxResponseBytes)
                throw new IOException("Oversized translated JSON response.");
            var bytes = _utf8.GetBytes(restored);
            await destination.WriteAsync(bytes.AsMemory(), ct);
            await destination.FlushAsync(ct);
            return bytes.LongLength;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }
}

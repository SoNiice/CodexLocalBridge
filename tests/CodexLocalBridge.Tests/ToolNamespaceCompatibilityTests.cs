using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexLocalBridge.Core.Compatibility;
using Xunit;
using static CodexLocalBridge.Core.Compatibility.ToolNamespaceCompatibility;

namespace CodexLocalBridge.Tests;

public sealed class ToolNamespaceCompatibilityTests
{
    private static readonly UTF8Encoding _utf8 = new(false, true);

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));
    }

    [Fact]
    public async Task NamespacesAndStreamingRemainCompatibleAsync()
    {
        static void Check(bool ok, string error)
        {
            if (!ok)
                throw new Exception(error);
        }
        const string request = """
        {"model":"qwen4:test","reasoning":{"effort":"none"},"input":[{"type":"function_call","namespace":"goals","name":"get_goal","call_id":"c1","arguments":"{}"},{"type":"function_call_output","call_id":"c1","output":"ok"},{"type":"function_call_output","namespace":"goals","name":"get_goal","output":"marker"}],"tools":[{"type":"function","name":"native"},{"type":"namespace","name":"goals","tools":[{"type":"function","name":"update_goal","strict":true,"description":"Mark goal status","parameters":{"type":"object"}},{"type":"function","name":"get_goal"}]},{"type":"namespace","name":"other","tools":[{"type":"function","name":"update_goal"}]}],"tool_choice":{"type":"function","namespace":"goals","name":"update_goal"}}
        """;
        var map = new ToolNamespaceCompatibility("GoalsOnly");
        byte[] adapted = LocalCompatibility.Adapt(_utf8.GetBytes(request), "qwen4:test", out var effort, toolNamespace: map);
        var root = JsonNode.Parse(adapted)!.AsObject();
        Check(map.Count == 2 && effort == "off", "Goal mapping / reasoning failed.");
        var tools = root["tools"]!.AsArray();
        Check(tools.Count == 4 && Text(tools[1]!["name"]) == "goals__update_goal" && tools[1]!["strict"]!.GetValue<bool>() && Text(tools[1]!["parameters"]!["type"]) == "object", "Goal tool schema lost.");
        Check(Text(tools[3]!["type"]) == "namespace" && Text(tools[3]!["name"]) == "other", "Other namespace changed.");
        Check(Text(root["tool_choice"]!["name"]) == "goals__update_goal" && root["tool_choice"]!["namespace"] is null, "Forced choice lost.");
        Check(Text(root["input"]![0]!["name"]) == "goals__get_goal" && root["input"]![0]!["namespace"] is null && Text(root["input"]![1]!["call_id"]) == "c1" && Text(root["input"]![2]!["role"]) == "assistant", "History replay failed.");
        const string item = """{"type":"function_call","name":"goals__update_goal","id":"fc1","call_id":"c2","arguments":"{\"status\":\"complete\",\"text\":\"goals__update_goal\"}"}""";
        var response = "{\"object\":\"response\",\"output\":[" + item + "]}";
        var output = JsonNode.Parse(map.RestoreJson(response))!["output"]![0]!;
        Check(Text(output["name"]) == "update_goal" && Text(output["namespace"]) == "goals" && Text(output["call_id"]) == "c2" && Text(output["arguments"])!.Contains("goals__update_goal"), "Nonstream restore failed.");
        using var jsonSource = new MemoryStream(_utf8.GetBytes(response));
        using var jsonDestination = new MemoryStream();
        using var jsonFirst = new CancellationTokenSource();
        await map.CopyJsonAsync(jsonSource, jsonDestination, jsonFirst, CancellationToken.None, () => { });
        Check(Text(JsonNode.Parse(jsonDestination.ToArray())!["output"]![0]!["namespace"]) == "goals", "Nonstream HTTP copy failed.");
        string added = "{\"type\":\"response.output_item.added\",\"output_index\":0,\"item\":" + item + "}";
        string done = added.Replace("output_item.added", "output_item.done", StringComparison.Ordinal);
        string complete = "{\"type\":\"response.completed\",\"response\":" + response + "}";
        const string delta = """{"type":"response.function_call_arguments.delta","item_id":"fc1","delta":"goals__update_goal"}""";
        const string plain = """{"type":"response.output_text.delta","delta":"goals__update_goal ü"}""";
        string multilineAdded = added.Replace(",\"item\":", ",\r\ndata: \"item\":", StringComparison.Ordinal);
        string sse = ":comment\r\nid: 9\r\nevent: response.output_item.added\r\ndata: " + multilineAdded + "\r\n\r\ndata: " + delta + "\n\ndata: " + plain + "\n\ndata: " + done + "\n\ndata: " + complete + "\n\ndata: [DONE]\n\n";
        using var src = new FragmentedStream(_utf8.GetBytes(sse));
        using var dst = new MemoryStream();
        using var first = new CancellationTokenSource();
        await map.CopySseAsync(src, dst, first, CancellationToken.None, () => { });
        string result = _utf8.GetString(dst.ToArray());
        Check(result.Contains(":comment\nid: 9\nevent: response.output_item.added\n") && result.Contains(delta) && result.Contains(plain) && result.EndsWith("data: [DONE]\n\n"), "SSE framing/text changed.");
        var events = result.Split('\n').Where(l => l.StartsWith("data: {", StringComparison.Ordinal)).Select(l => JsonNode.Parse(l[6..])!).ToArray();
        Check(events.Length == 5 && Text(events[0]["item"]!["namespace"]) == "goals" && Text(events[3]["item"]!["name"]) == "update_goal" && Text(events[4]["response"]!["output"]![0]!["namespace"]) == "goals", "SSE Goal restore failed.");
        var compact = new ToolNamespaceCompatibility("GoalsOnly");
        var replay = JsonNode.Parse("""{"tools":[],"input":[{"type":"function_call","namespace":"goals","name":"get_goal","call_id":"c1","arguments":"{}"}]}""")!.AsObject();
        Check(compact.Adapt(replay) && compact.Count == 0 && replay["tools"]!.AsArray().Count == 0 && Text(replay["input"]![0]!["name"]) == "goals__get_goal" && compact.RestoreJson(response) == response, "Compaction re-enabled tools or failed replay.");
        var collision = JsonNode.Parse("""{"tools":[{"type":"function","name":"goals__update_goal"},{"type":"namespace","name":"goals","tools":[{"type":"function","name":"update_goal"}]}]}""")!.AsObject();
        try
        {
            new ToolNamespaceCompatibility("GoalsOnly").Adapt(collision);
            throw new Exception("Alias collision accepted.");
        }
        catch (JsonException) { }
        var noGoal = new ToolNamespaceCompatibility("GoalsOnly");
        Check(!noGoal.Adapt(JsonNode.Parse("""{"tools":[{"type":"function","name":"native"}]}""")!.AsObject()) && noGoal.Count == 0, "Ordinary requests changed.");
        // General namespace coverage, including repeated short names, long/Unicode names,
        // filtering, no-tool history, exact restoration, and not rewriting text/arguments.
        var full = new ToolNamespaceCompatibility();
        var all = JsonNode.Parse("""
        {"tools":[{"type":"function","name":"native"},{"type":"namespace","name":"goals","tools":[{"type":"function","name":"update_goal"}]},{"type":"namespace","name":"multi_agent_v1","tools":[{"type":"function","name":"send_input","parameters":{"type":"object"}}]},{"type":"namespace","name":"mcp__codex_apps__github","tools":[{"type":"function","name":"send_input"}]},{"type":"web_search"}],"input":[{"type":"function_call","namespace":"multi_agent_v1","name":"send_input","arguments":"{}","call_id":"old"}],"tool_choice":{"type":"allowed_tools","mode":"required","tools":[{"type":"function","namespace":"multi_agent_v1","name":"send_input"}]}}
        """)!.AsObject();
        Check(full.Adapt(all) && full.Count == 3, "Full profile mapping failed.");
        var a = Alias("multi_agent_v1", "send_input");
        var b = Alias("mcp__codex_apps__github", "send_input");
        Check(a != b && a.Length <= 64 && b.Length <= 64 && Alias(new string('ü', 100), new string('x', 100)).Length <= 64, "Alias identity/length failed.");
        Check(Text(all["input"]![0]!["name"]) == a && Text(all["tool_choice"]!["tools"]![0]!["name"]) == a && Text(all["tool_choice"]!["mode"]) == "required", "General history/choice failed.");
        Check(Text(all["tools"]![2]!["parameters"]!["type"]) == "object" && Text(all["tools"]![4]!["type"]) == "web_search", "General schema or nonnamespace tool changed.");
        var genericResponse = new JsonObject { ["object"] = "response", ["output"] = new JsonArray(new JsonObject { ["type"] = "function_call", ["name"] = b, ["call_id"] = "new", ["arguments"] = a }) }.ToJsonString();
        var restored = JsonNode.Parse(full.RestoreJson(genericResponse))!["output"]![0]!;
        Check(Text(restored["namespace"]) == "mcp__codex_apps__github" && Text(restored["name"]) == "send_input" && Text(restored["arguments"]) == a && Text(restored["call_id"]) == "new", "General restoration failed.");
        string genericEvent = new JsonObject { ["type"] = "response.output_item.done", ["item"] = JsonNode.Parse(genericResponse)!["output"]![0]!.DeepClone() }.ToJsonString();
        Check(Text(JsonNode.Parse(full.RestoreJson(genericEvent))!["item"]!["namespace"]) == "mcp__codex_apps__github", "General SSE restore failed.");
        var profiles = """
        {"tools":[{"type":"function","name":"native"},{"type":"namespace","name":"goals","tools":[{"type":"function","name":"get_goal"}]},{"type":"namespace","name":"mcp__codex_apps__github","tools":[{"type":"function","name":"send_input"}]},{"type":"namespace","name":"mcp__other","tools":[{"type":"function","name":"test"}]}],"input":[{"type":"function_call","namespace":"mcp__codex_apps__github","name":"send_input","call_id":"old","arguments":"{}"}]}
        """;
        var coding = new ToolNamespaceCompatibility("All", "Coding");
        var codingRoot = JsonNode.Parse(profiles)!.AsObject();
        Check(coding.Adapt(codingRoot) && coding.Count == 1 && codingRoot["tools"]!.AsArray().Count == 2 && Text(codingRoot["input"]![0]!["name"]) == b && coding.RestoreJson(genericResponse) == genericResponse, "Coding filtering/history authorization failed.");
        var development = new ToolNamespaceCompatibility("All", "Development");
        Check(development.Adapt(JsonNode.Parse(profiles)!.AsObject()) && development.Count == 2, "Development filtering failed.");
        var disabled = new ToolNamespaceCompatibility("Disabled");
        Check(!disabled.Adapt(JsonNode.Parse(profiles)!.AsObject()) && disabled.Count == 0, "Disabled mode changed tools.");
        var restricted = JsonNode.Parse(profiles)!.AsObject();
        restricted["tool_choice"] = new JsonObject { ["type"] = "function", ["namespace"] = "mcp__codex_apps__github", ["name"] = "send_input" };
        try
        {
            new ToolNamespaceCompatibility("All", "Coding").Adapt(restricted);
            throw new Exception("Filtered required choice accepted.");
        }
        catch (JsonException) { }
        var collisionGeneral = JsonNode.Parse(profiles)!.AsObject();
        collisionGeneral["tools"]!.AsArray().Add(new JsonObject { ["type"] = "function", ["name"] = b });
        try
        {
            new ToolNamespaceCompatibility().Adapt(collisionGeneral);
            throw new Exception("General alias collision accepted.");
        }
        catch (JsonException) { }
        var historical = JsonNode.Parse("""{"tools":[],"input":[{"type":"function_call","namespace":"multi_agent_v1","name":"send_input","call_id":"old","arguments":"{}"}]}""")!.AsObject();
        var historyOnly = new ToolNamespaceCompatibility();
        Check(historyOnly.Adapt(historical) && historyOnly.Count == 0 && Text(historical["input"]![0]!["name"]) == a && historyOnly.RestoreJson(genericResponse) == genericResponse, "General no-tool compaction replay failed.");
        // Offline, deterministic streaming regression: multiple calls (including two
        // namespaces with the same short name), fragmented UTF-8 and mixed line endings.
        var streamMap = new ToolNamespaceCompatibility("All", "Full");
        var streamRequest = JsonNode.Parse(profiles)!.AsObject();
        streamRequest["tools"]!.AsArray().Add(new JsonObject { ["type"] = "namespace", ["name"] = "multi_agent_v1", ["tools"] = new JsonArray(new JsonObject { ["type"] = "function", ["name"] = "send_input" }) });
        Check(streamMap.Adapt(streamRequest), "Streaming map setup failed.");
        var firstItem = new JsonObject { ["type"] = "function_call", ["name"] = a, ["call_id"] = "call-a", ["id"] = "fc-a", ["arguments"] = "{\"text\":\"ü\"}" };
        var secondItem = new JsonObject { ["type"] = "function_call", ["name"] = b, ["call_id"] = "call-b", ["id"] = "fc-b", ["arguments"] = a };
        string Event(string type, JsonObject call, int index) => new JsonObject { ["type"] = type, ["item"] = call.DeepClone(), ["output_index"] = index }.ToJsonString();
        string e1 = Event("response.output_item.added", firstItem, 0);
        string e2 = Event("response.output_item.added", secondItem, 1);
        string e3 = Event("response.output_item.done", firstItem, 0);
        string e4 = Event("response.output_item.done", secondItem, 1);
        string e5 = new JsonObject { ["type"] = "response.completed", ["response"] = new JsonObject { ["output"] = new JsonArray(firstItem.DeepClone(), secondItem.DeepClone()) } }.ToJsonString();
        string mixed = "data: " + e1 + "\r\n\r\n" + "data: " + e2 + "\r\r" + "data: " + plain + "\n\n" + "data: " + e3 + "\n\n" + "data: " + e4 + "\r\n\r\n" + "data: " + e5 + "\n\n";
        using var mixedSource = new FragmentedStream(_utf8.GetBytes(mixed));
        using var mixedDestination = new MemoryStream();
        using var mixedFirst = new CancellationTokenSource();
        int firstReads = 0;
        await streamMap.CopySseAsync(mixedSource, mixedDestination, mixedFirst, CancellationToken.None, () => firstReads++);
        var translatedEvents = _utf8.GetString(mixedDestination.ToArray()).Split('\n').Where(l => l.StartsWith("data: {", StringComparison.Ordinal)).Select(l => JsonNode.Parse(l[6..])!).ToArray();
        Check(firstReads == 1 && translatedEvents.Length == 6 && streamMap.RestoredCallCount == 2, "Multi-call SSE count failed.");
        Check(Text(translatedEvents[0]["item"]!["namespace"]) == "multi_agent_v1" && Text(translatedEvents[1]["item"]!["namespace"]) == "mcp__codex_apps__github" &&
            Text(translatedEvents[3]["item"]!["call_id"]) == "call-a" && Text(translatedEvents[4]["item"]!["call_id"]) == "call-b" &&
            Text(translatedEvents[5]["response"]!["output"]![0]!["arguments"]) == Text(firstItem["arguments"]) && Text(translatedEvents[5]["response"]!["output"]![1]!["arguments"]) == a,
            "Multi-call SSE identity or arguments failed.");
        // Conflicting namespace or call identity must not be forwarded as a valid tool.
        var conflict = (JsonObject)firstItem.DeepClone();
        conflict["namespace"] = "wrong";
        try
        {
            streamMap.RestoreJson(Event("response.output_item.done", conflict, 0));
            throw new Exception("Conflicting namespace accepted.");
        }
        catch (JsonException) { }
        conflict = (JsonObject)secondItem.DeepClone();
        conflict["call_id"] = "call-a";
        try
        {
            streamMap.RestoreJson(Event("response.output_item.done", conflict, 0));
            throw new Exception("Conflicting call ID accepted.");
        }
        catch (JsonException) { }
        try
        {
            _ = new ToolNamespaceCompatibility("bad-mode");
            throw new Exception("Invalid mode accepted.");
        }
        catch (ArgumentOutOfRangeException) { }
        try
        {
            _ = new ToolNamespaceCompatibility("All", "bad-profile");
            throw new Exception("Invalid profile accepted.");
        }
        catch (ArgumentOutOfRangeException) { }
        // A Unicode frame has 10 raw bytes, not 9 chars. Check exact bound and rejection
        // before any oversized frame reaches the downstream writer.
        byte[] unicodeFrame = _utf8.GetBytes("data: ü\n\n");
        var plainMap = new ToolNamespaceCompatibility();
        using var bomSource = new FragmentedStream(_utf8.GetBytes("\uFEFFdata: ok\r\n\r\n"));
        using var bomDest = new MemoryStream();
        using var bomFirst = new CancellationTokenSource();
        await plainMap.CopySseAsync(bomSource, bomDest, bomFirst, CancellationToken.None, () => { });
        Check(_utf8.GetString(bomDest.ToArray()) == "data: ok\n\n", "Leading SSE BOM handling failed.");
        using var exact = new FragmentedStream(unicodeFrame);
        using var exactDest = new MemoryStream();
        using var exactFirst = new CancellationTokenSource();
        Check(await plainMap.CopySseAsync(exact, exactDest, exactFirst, CancellationToken.None, () => { }, maxFrameBytes: 10) == 10, "Exact UTF-8 frame bound failed.");
        using var oversized = new FragmentedStream(unicodeFrame);
        using var oversizedDest = new MemoryStream();
        using var oversizedFirst = new CancellationTokenSource();
        try
        {
            await plainMap.CopySseAsync(oversized, oversizedDest, oversizedFirst, CancellationToken.None, () => { }, maxFrameBytes: 9);
            throw new Exception("Oversized UTF-8 frame accepted.");
        }
        catch (IOException) { }
        Check(oversizedDest.Length == 0, "Oversized frame was forwarded.");
        using var invalid_utf8 = new FragmentedStream(new byte[] { 0xff, 10, 10 });
        using var invalidDest = new MemoryStream();
        using var invalidFirst = new CancellationTokenSource();
        try
        {
            await plainMap.CopySseAsync(invalid_utf8, invalidDest, invalidFirst, CancellationToken.None, () => { });
            throw new Exception("Invalid UTF-8 accepted.");
        }
        catch (DecoderFallbackException) { }
        Console.WriteLine("Bounded UTF-8 SSE, multi-call streaming and configuration self-tests passed.");
        Console.WriteLine("General namespace, filtering, history and isolation self-tests passed.");
        Console.WriteLine("Goal namespace request, response, SSE, history and collision self-tests passed.");
    }
}

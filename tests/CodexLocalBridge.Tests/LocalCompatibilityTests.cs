using System.Text.Json;
using System.Text.Json.Nodes;
using CodexLocalBridge.Core.Compatibility;
using Xunit;
using static CodexLocalBridge.Core.Compatibility.LocalCompatibility;

namespace CodexLocalBridge.Tests;

public sealed class LocalCompatibilityTests
{
    [Fact]
    public void ReasoningAndHistoryRemainCompatible()
    {
        static byte[] Bytes(string s) => System.Text.Encoding.UTF8.GetBytes(s);
        var raw = Bytes("""{"model":"qwen4:test","input":"test","reasoning":{"effort":"none","summary":"auto"},"tools":[{"type":"function","name":"test"}]}""");
        var converted = Adapt(raw, "qwen4:test", out var effort);
        using var doc = JsonDocument.Parse(converted);
        var obj = doc.RootElement;
        if (effort != "off" || obj.GetProperty("reasoning").GetProperty("effort").GetString() != "off" ||
            obj.GetProperty("reasoning").GetProperty("summary").GetString() != "auto" ||
            obj.GetProperty("input").GetString() != "test" || obj.GetProperty("tools")[0].GetProperty("name").GetString() != "test")
            throw new Exception("Mapping/preservation test failed.");
        var low = Bytes("""{"reasoning":{"effort":"low"}}""");
        if (!ReferenceEquals(low, Adapt(low, "qwen4:test", out _)))
            throw new Exception("Native passthrough failed.");
        var padded = new byte[low.Length + 16];
        low.CopyTo(padded, 8);
        ReadOnlyMemory<byte> slice = padded.AsMemory(8, low.Length);
        using var sliceDocument = JsonDocument.Parse(slice);
        var sameSlice = AdaptMemory(slice, "qwen4:test", out _, parsed: JsonObject.Create(sliceDocument.RootElement));
        if (!sameSlice.Equals(slice) || !sameSlice.Span.SequenceEqual(low))
            throw new Exception("Memory slice passthrough failed.");
        if (!ReferenceEquals(raw, Adapt(raw, "other-model", out _)))
            throw new Exception("Non-Qwen passthrough failed.");
        var top = Bytes("""{"reasoning_effort":"none"}""");
        using var topDoc = JsonDocument.Parse(Adapt(top, "qwen4:test", out _));
        if (topDoc.RootElement.TryGetProperty("reasoning_effort", out _) || topDoc.RootElement.GetProperty("reasoning").GetProperty("effort").GetString() != "off")
            throw new Exception("Top-level mapping failed.");
        try
        {
            Adapt(Bytes("""{"reasoning":{"effort":"medium"}}"""), "qwen4:test", out _);
            throw new Exception("Invalid effort accepted.");
        }
        catch (JsonException) { }
        var history = Bytes("""{"input":[{"role":"assistant","content":"hello"},{"type":"reasoning","summary":null},{"type":"reasoning","summary":[{"text":"summary"}]},{"type":"additional_tools","role":"developer","tools":[]},{"type":"function_call_output","call_id":"c1","output":"ok"}],"tools":[]}""");
        using var normalized = JsonDocument.Parse(Adapt(history, "qwen4:test", out _));
        var items = normalized.RootElement.GetProperty("input");
        if (items.GetArrayLength() != 3 || items[0].GetProperty("type").GetString() != "message" || items[1].GetProperty("content")[0].GetProperty("text").GetString() != "summary" || items[2].GetProperty("call_id").GetString() != "c1")
            throw new Exception("History normalization failed.");
        var goal = Bytes("""{"model":"qwen4:test","input":[{"type":"function_call","call_id":"c1","name":"test","arguments":"{}"},{"type":"function_call_output","call_id":"c1","output":"paired"},{"type":"function_call_output","name":"goal","namespace":"test","output":"GOAL_MARKER"}],"tools":[]}""");
        using var goalDoc = JsonDocument.Parse(goal);
        var goalOut = Adapt(goal, "qwen4:test", out _, parsed: JsonObject.Create(goalDoc.RootElement));
        using var replay = JsonDocument.Parse(goalOut);
        var g = replay.RootElement.GetProperty("input");
        if (g.GetArrayLength() != 3 || g[1].GetProperty("call_id").GetString() != "c1" || g[2].GetProperty("role").GetString() != "assistant" || !g[2].GetProperty("content")[0].GetProperty("text").GetString()!.Contains("GOAL_MARKER"))
            throw new Exception("Goal replay normalization failed.");
        if (!ReferenceEquals(goal, Adapt(goal, "cloud", out _)))
            throw new Exception("Cloud passthrough failed.");
        Console.WriteLine("Reasoning/history compatibility self-tests passed.");
    }
}

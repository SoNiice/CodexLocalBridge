using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;

namespace CodexLocalBridge.Host.Dashboard;

internal sealed class DashboardProbe(BridgeConfiguration configuration, CatalogStore catalogs, RuntimeSettingsStore settings, BridgeStatistics statistics, IHttpClientFactory clients) : IDisposable
{
    private const int MaxProbeResponseBytes = 2 * 1024 * 1024;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ProbeResult> RunAsync(string kind, CancellationToken cancellationToken, string? requestedModel = null)
    {
        var clock = Stopwatch.StartNew();
        var checks = new List<string>();
        var catalog = catalogs.Current;
        var registration = catalog.Registrations.FirstOrDefault(entry => entry.Enabled && (requestedModel is null ? entry.Policy.Adapter == "Qwen4" : entry.Id == requestedModel))
            ?? catalog.Registrations.FirstOrDefault(entry => entry.Enabled && (requestedModel is null || entry.Id == requestedModel));
        var model = registration?.Id;
        ProbeResult Result(bool passed, string message) => new(passed, message + " No tool was executed.", clock.ElapsedMilliseconds, model, checks.ToArray());
        if (catalog.SharedPrefix is null || registration is null || model is null)
            return Result(false, "Choose an enabled local model.");
        if (!await _gate.WaitAsync(0, cancellationToken))
            return Result(false, "A compatibility probe is already running.");

        try
        {
            var runtime = settings.Current;
            if (statistics.Snapshot(runtime.NamespaceMode, runtime.ToolProfile).Local.Active > 0)
                return Result(false, "Wait until local inference is idle.");
            var (toolNamespace, name) = kind switch
            {
                "native" => ((string?)null, "bridge_echo"),
                "goals" => ("goals", "update_goal"),
                "agents" => ("multi_agent_v1", "send_input"),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            var mode = registration.Policy.NamespaceMode ?? runtime.NamespaceMode;
            if (toolNamespace is not null && registration.Policy.Adapter != "Native" && (mode == "Disabled" || (mode == "GoalsOnly" && toolNamespace != "goals")))
                return Result(false, "The selected compatibility policy does not translate this namespace.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(110));
            using var client = clients.CreateClient("probe");
            var destination = new Uri(configuration.Origin + catalog.SharedPrefix + "/responses");
            var request = CreateRequest(model, toolNamespace, name, registration.Policy.Adapter == "Qwen4" || registration.ReasoningLevels.Contains("none"));
            var first = await SendAsync(client, destination, request, deadline.Token);
            using var document = JsonDocument.Parse(first);
            if (!TryFindCall(document.RootElement, toolNamespace, name, out var call) || !HasExpectedArguments(call))
                return Result(false, "Model did not return the expected function identity, call ID and arguments. Retry when idle; sampling variability can affect live probes.");
            checks.Add("Non-streaming call identity and arguments");

            var marker = "BRIDGE_OK_" + Guid.NewGuid().ToString("N")[..8];
            var input = request["input"]!.AsArray();
            var syntheticCall = new JsonObject { ["type"] = "function_call", ["call_id"] = Text(call, "call_id"), ["name"] = name, ["arguments"] = Text(call, "arguments") };
            if (toolNamespace is not null)
                syntheticCall["namespace"] = toolNamespace;
            input.Add(syntheticCall);
            input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = Text(call, "call_id"), ["output"] = marker });
            request["tool_choice"] = "none";
            var second = await SendAsync(client, destination, request, deadline.Token);
            using var reply = JsonDocument.Parse(second);
            if (!HasMarker(reply.RootElement, marker))
                return Result(false, "The model did not repeat the fixed synthetic tool result.");
            checks.Add("Synthetic tool-result history round trip");

            request = CreateRequest(model, toolNamespace, name, registration.Policy.Adapter == "Qwen4" || registration.ReasoningLevels.Contains("none"));
            request["stream"] = true;
            var streamed = await SendAsync(client, destination, request, deadline.Token);
            if (!ValidateSse(Encoding.UTF8.GetString(streamed.Span), toolNamespace, name))
                return Result(false, "SSE added/done/completed function identity or arguments did not match.");
            checks.Add("Streaming added/done/completed identity and arguments");
            return Result(true, "All three compatibility checks passed.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException or InvalidOperationException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            return Result(false, "Probe failed or timed out (" + exception.GetType().Name + ").");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private static async Task<ReadOnlyMemory<byte>> SendAsync(HttpClient client, Uri destination, JsonObject request, CancellationToken cancellationToken)
    {
        using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, destination) { Content = content };
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await RequestBuffer.ReadAsync(stream, response.Content.Headers.ContentLength, MaxProbeResponseBytes, cancellationToken);
    }

    private static JsonObject CreateRequest(string model, string? toolNamespace, string name, bool useNoneEffort)
    {
        var function = new JsonObject
        {
            ["type"] = "function",
            ["name"] = name,
            ["description"] = "Synthetic diagnostic function. Return the supplied value. No tool will actually execute.",
            ["strict"] = true,
            ["parameters"] = JsonNode.Parse("""{"type":"object","properties":{"value":{"type":"string"}},"required":["value"],"additionalProperties":false}""")
        };
        var tool = toolNamespace is null ? function : new JsonObject
        {
            ["type"] = "namespace",
            ["name"] = toolNamespace,
            ["description"] = "Synthetic compatibility probe. No actual agent or goal is contacted.",
            ["tools"] = new JsonArray(function)
        };
        var request = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonArray(new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = $"Call the supplied synthetic function {name} with value hello, then report its exact result. Do not output prose before the call." }) }),
            ["tools"] = new JsonArray(tool),
            ["tool_choice"] = "required",
            ["stream"] = false,
            ["max_output_tokens"] = 256,
            ["store"] = false
        };
        if (useNoneEffort)
            request["reasoning"] = new JsonObject { ["effort"] = "none" };
        return request;
    }

    internal static bool ValidateResponse(ReadOnlyMemory<byte> body, string? toolNamespace, string name)
    {
        using var document = JsonDocument.Parse(body);
        return TryFindCall(document.RootElement, toolNamespace, name, out var call) && HasExpectedArguments(call);
    }

    internal static bool ValidateSse(string text, string? toolNamespace, string name)
    {
        var added = new List<string>();
        var done = new List<string>();
        var completed = new List<string>();
        foreach (var frame in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var payload = string.Join('\n', frame.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)).Select(line => line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..]));
            if (payload is "" or "[DONE]")
                continue;
            using var parsed = JsonDocument.Parse(payload);
            var root = parsed.RootElement;
            var type = Text(root, "type");
            if ((type is "response.output_item.added" or "response.output_item.done") && root.TryGetProperty("item", out var item) && MatchesCall(item, toolNamespace, name) && Text(item, "call_id") is { Length: > 0 } id)
            {
                if (type == "response.output_item.added")
                    added.Add(id);
                else if (HasExpectedArguments(item))
                    done.Add(id);
            }
            else if (type == "response.completed" && root.TryGetProperty("response", out var response) && TryFindCall(response, toolNamespace, name, out var call) && HasExpectedArguments(call))
            {
                completed.Add(Text(call, "call_id")!);
            }
        }
        return added.Count == 1 && done.Count == 1 && completed.Count == 1 && added[0] == done[0] && done[0] == completed[0];
    }

    private static bool TryFindCall(JsonElement root, string? toolNamespace, string name, out JsonElement call)
    {
        call = default;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array)
            return false;
        var calls = output.EnumerateArray().Where(item => Text(item, "type") == "function_call").ToArray();
        if (calls.Length != 1 || !MatchesCall(calls[0], toolNamespace, name) || string.IsNullOrWhiteSpace(Text(calls[0], "call_id")))
            return false;
        call = calls[0];
        return true;
    }

    private static bool MatchesCall(JsonElement item, string? toolNamespace, string name) => Text(item, "type") == "function_call" && Text(item, "name") == name && (toolNamespace is null ? string.IsNullOrEmpty(Text(item, "namespace")) : Text(item, "namespace") == toolNamespace);

    private static bool HasExpectedArguments(JsonElement item)
    {
        if (Text(item, "arguments") is not { } arguments)
            return false;
        using var parsed = JsonDocument.Parse(arguments);
        return Text(parsed.RootElement, "value") == "hello";
    }

    private static bool HasMarker(JsonElement root, string marker)
    {
        if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array)
            return false;
        return output.EnumerateArray().Any(item => Text(item, "type") == "message" && item.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(part => Text(part, "type") == "output_text" && Text(part, "text")?.Contains(marker, StringComparison.Ordinal) == true));
    }

    private static string? Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

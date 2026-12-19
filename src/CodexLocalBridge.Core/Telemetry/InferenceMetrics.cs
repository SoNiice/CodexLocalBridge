using System.Text.Json;

namespace CodexLocalBridge.Core.Telemetry;

internal sealed record InferenceMetrics(long? InputTokens, long? OutputTokens, long? TotalTokens, long? CachedTokens, double? PromptTokensPerSecond, double? GenerationTokensPerSecond, long? ReasoningTokens = null)
{
    public static InferenceMetrics? TryRead(string payload)
    {
        if (!payload.Contains("\"usage\"", StringComparison.Ordinal) && !payload.Contains("\"timings\"", StringComparison.Ordinal))
            return null;

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 256 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var response = root;
            if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
            {
                if (type.GetString() is not ("response.completed" or "response.incomplete") || !root.TryGetProperty("response", out response) || response.ValueKind != JsonValueKind.Object)
                    return null;
            }
            else if (!root.TryGetProperty("object", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != "response")
            {
                return null;
            }

            var usage = Object(response, "usage");
            var details = Object(usage, "input_tokens_details");
            var outputDetails = Object(usage, "output_tokens_details");
            var timings = Object(response, "timings");
            if (timings.ValueKind == JsonValueKind.Undefined)
                timings = Object(root, "timings");

            var metrics = new InferenceMetrics(Integer(usage, "input_tokens"), Integer(usage, "output_tokens"), Integer(usage, "total_tokens"), Integer(details, "cached_tokens"), Number(timings, "prompt_per_second"), Number(timings, "predicted_per_second"), Integer(outputDetails, "reasoning_tokens"));
            return metrics.InputTokens is null && metrics.OutputTokens is null && metrics.TotalTokens is null && metrics.CachedTokens is null && metrics.PromptTokensPerSecond is null && metrics.GenerationTokensPerSecond is null && metrics.ReasoningTokens is null ? null : metrics;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement Object(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object ? value : default;

    private static long? Integer(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= 0 ? number : null;

    private static double? Number(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) && number >= 0 ? number : null;
}

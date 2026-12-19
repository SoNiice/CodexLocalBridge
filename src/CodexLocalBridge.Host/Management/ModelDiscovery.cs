using System.Text.Json;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Configuration;

namespace CodexLocalBridge.Host.Management;

internal sealed class ModelDiscovery(BridgeConfiguration configuration, IHttpClientFactory clients)
{
    public async Task<DiscoveredModel[]> ReadAsync(CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient("telemetry");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(configuration.Backend, "models"));
        BackendAuthorization.Apply(request, configuration.BackendApiKey);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var bytes = await RequestBuffer.ReadAsync(stream, response.Content.Headers.ContentLength, BridgeLimits.CatalogBytes, deadline.Token);
        using var document = JsonDocument.Parse(bytes);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unexpected llama-swap model listing.");

        var result = new Dictionary<string, DiscoveredModel>(StringComparer.Ordinal);
        foreach (var entry in data.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 256 } id || id.Any(char.IsControl))
                continue;
            var name = entry.TryGetProperty("name", out var display) && display.ValueKind == JsonValueKind.String ? display.GetString() : null;
            int? context = null;
            if (entry.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("n_ctx", out var runtime) && runtime.ValueKind == JsonValueKind.Number && runtime.TryGetInt32(out var size) && size > 0)
                context = size;
            if (!result.TryAdd(id, new DiscoveredModel(id, string.IsNullOrWhiteSpace(name) ? id : name, context)))
                throw new InvalidDataException("Duplicate model identifier in llama-swap listing.");
        }
        return result.Values.OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

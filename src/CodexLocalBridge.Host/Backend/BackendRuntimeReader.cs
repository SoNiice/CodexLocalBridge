using System.Text.Json;

namespace CodexLocalBridge.Host.Backend;

internal sealed record BackendRuntimeInfo(string? ModelPath, long? ContextTokens, long? TrainedContextTokens, long? ParallelSlots, long? GpuLayers, long? Threads, DateTimeOffset ReadAt);

internal static class BackendRuntimeReader
{
    private const int MaximumBytes = 64 * 1024;
    private static readonly HttpClient _client = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Proxy = null,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
    }

    public static async Task<BackendRuntimeInfo?> ReadAsync(Uri backend, string? apiKey, CancellationToken cancellationToken)
    {
        var address = new Uri(backend.GetLeftPart(UriPartial.Authority) + "/props");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        BackendAuthorization.Apply(request, apiKey);
        using var response = await _client.SendAsync(request, deadline.Token);
        if (!response.IsSuccessStatusCode)
            return null;
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, deadline.Token);
            if (read == 0)
                break;
            if (buffer.Length + read > MaximumBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
        try
        {
            buffer.Position = 0;
            using var document = await JsonDocument.ParseAsync(buffer, new JsonDocumentOptions { MaxDepth = 16 }, deadline.Token);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var root = document.RootElement;
            return new BackendRuntimeInfo(
                root.TryGetProperty("model_path", out var model) && model.ValueKind == JsonValueKind.String ? model.GetString() : null,
                Number(root, "n_ctx"),
                Number(root, "n_ctx_train"),
                Number(root, "n_parallel"),
                Number(root, "n_gpu_layers"),
                Number(root, "n_threads"),
                DateTimeOffset.UtcNow);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static long? Number(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
}

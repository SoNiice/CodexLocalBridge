using System.Text.Json;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Configuration;

namespace CodexLocalBridge.Host.Telemetry;

internal sealed class BackendMonitor
{
    private const int MaxStatusBytes = 256 * 1024;
    private readonly BridgeConfiguration _configuration;
    private readonly IHttpClientFactory _clientFactory;

    public BackendMonitor(BridgeConfiguration configuration, IHttpClientFactory clientFactory)
    {
        _configuration = configuration;
        _clientFactory = clientFactory;
    }

    public async Task<BackendSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        using var client = _clientFactory.CreateClient("telemetry");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var reachable = false;
        try
        {
            using var healthRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(_configuration.BackendRoot, "health"));
            BackendAuthorization.Apply(healthRequest, _configuration.BackendApiKey);
            using var health = await client.SendAsync(healthRequest, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            reachable = true;
            if (!health.IsSuccessStatusCode)
                return new BackendSnapshot(true, false, [], $"Health HTTP {(int)health.StatusCode}");

            using var runningRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(_configuration.BackendRoot, "running"));
            BackendAuthorization.Apply(runningRequest, _configuration.BackendApiKey);
            using var running = await client.SendAsync(runningRequest, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!running.IsSuccessStatusCode)
                return new BackendSnapshot(true, false, [], $"Running status HTTP {(int)running.StatusCode}");

            await using var stream = await running.Content.ReadAsStreamAsync(deadline.Token);
            var body = await RequestBuffer.ReadAsync(stream, running.Content.Headers.ContentLength, MaxStatusBytes, deadline.Token);
            return new BackendSnapshot(true, true, ParseRunning(body), "Online");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            return new BackendSnapshot(reachable, false, [], reachable ? "Status unavailable" : "Unreachable");
        }
    }

    internal static IReadOnlyList<RunningModelSnapshot> ParseRunning(ReadOnlyMemory<byte> body)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("running", out var running) || running.ValueKind != JsonValueKind.Array)
            throw new JsonException("Invalid running model status.");

        var models = new List<RunningModelSnapshot>();
        foreach (var entry in running.EnumerateArray().Take(128))
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("model", out var model) || model.ValueKind != JsonValueKind.String)
                continue;

            var name = model.GetString();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512)
                continue;

            var state = entry.TryGetProperty("state", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            models.Add(new RunningModelSnapshot(name, state is { Length: > 0 and <= 64 } ? state : "unknown"));
        }

        return models;
    }
}

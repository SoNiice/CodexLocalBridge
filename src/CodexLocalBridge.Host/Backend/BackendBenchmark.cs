using System.Diagnostics;
using System.Net.Http.Json;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Host.Management;

namespace CodexLocalBridge.Host.Backend;

internal sealed class BackendBenchmark(BridgeConfiguration configuration, BackendMaintenance maintenance, ModelDiscovery discovery, IHttpClientFactory clients)
{
    private const int MaximumResponseBytes = 2 * 1024 * 1024;
    private const string Prompt = "Write 12 concise, numbered C# code readability guidelines. Use one sentence per guideline.";

    public async Task<BackendBenchmarkResult> RunAsync(string model, CancellationToken cancellationToken)
    {
        using var lease = maintenance.Enter();
        if (!(await discovery.ReadAsync(cancellationToken)).Any(entry => entry.Id == model))
            throw new ArgumentException("Select a model currently advertised by llama-swap.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(110));
        using var client = clients.CreateClient("probe");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(configuration.Backend, "responses"))
        {
            Content = JsonContent.Create(new { model, input = Prompt, stream = true, max_output_tokens = 256, store = false })
        };
        BackendAuthorization.Apply(request, configuration.BackendApiKey);
        using var observer = new InferenceMetricsObserver(streaming: true);
        var clock = Stopwatch.StartNew();
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var headers = clock.ElapsedMilliseconds;
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"The llama-swap benchmark returned HTTP {(int)response.StatusCode}.");
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[16384];
            long? firstBody = null;
            long bytes = 0;
            while (true)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(), deadline.Token);
                if (count == 0)
                    break;
                firstBody ??= clock.ElapsedMilliseconds;
                bytes += count;
                if (bytes > MaximumResponseBytes)
                    throw new InvalidOperationException("The benchmark response exceeded 2 MiB.");
                observer.Observe(buffer.AsSpan(0, count));
            }
            observer.Complete();
            if (firstBody is null)
                throw new InvalidOperationException("llama-swap returned no response body.");
            return new BackendBenchmarkResult(model, DateTimeOffset.UtcNow, headers, firstBody.Value, clock.ElapsedMilliseconds, bytes, observer.Metrics);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The local benchmark timed out after 110 seconds. Load the model first or use a shorter runtime context.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Could not complete the local benchmark. Check llama-swap readiness.");
        }
    }
}

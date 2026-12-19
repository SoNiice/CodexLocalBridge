using System.Buffers;
using System.Diagnostics;
using System.Net.Http.Headers;
using CodexLocalBridge.Core.Compatibility;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Host.Inspection;
using CodexLocalBridge.Host.Persistence;

namespace CodexLocalBridge.Host.Routing;

internal sealed class BridgeForwarder
{
    private static readonly Uri _cloudBase = new("https://chatgpt.com/backend-api/codex/");
    private readonly BridgeConfiguration _configuration;
    private readonly IHttpClientFactory _clientFactory;
    private readonly ILogger _log;
    private readonly BridgeStatistics _statistics;
    private readonly TrafficCaptureStore? _captures;
    private readonly RequestHistoryStore? _history;

    public BridgeForwarder(BridgeConfiguration configuration, IHttpClientFactory clientFactory, ILoggerFactory loggerFactory, BridgeStatistics statistics, TrafficCaptureStore? captures = null, RequestHistoryStore? history = null)
    {
        _configuration = configuration;
        _clientFactory = clientFactory;
        _log = loggerFactory.CreateLogger("Bridge");
        _statistics = statistics;
        _captures = captures;
        _history = history;
    }

    public async Task ForwardAsync(HttpContext context, string endpoint, bool cloud, RuntimeSettings settings, ReadOnlyMemory<byte>? body = null, ToolNamespaceCompatibility? toolNamespace = null, long? originalBodyBytes = null, string? model = null, ReadOnlyMemory<byte>? originalBody = null, RequestDetails? details = null)
    {
        if (endpoint is not ("models" or "responses" or "responses/compact"))
            throw new ArgumentOutOfRangeException(nameof(endpoint));

        var destination = new Uri(cloud ? _cloudBase : _configuration.Backend, endpoint);
        var clock = Stopwatch.StartNew();
        var id = Guid.NewGuid().ToString("N");
        var cancellationToken = context.RequestAborted;
        long received = 0;
        long? firstBodyMs = null;
        var outcome = ForwardOutcome.Failed;
        string? errorKind = null;
        InferenceMetricsObserver? observer = null;
        long? forwardedBytes = body?.Length is int length ? length : context.Request.ContentLength;
        if (!HttpMethods.IsPost(context.Request.Method))
            forwardedBytes = 0;

        _statistics.Begin(cloud, originalBodyBytes ?? forwardedBytes, forwardedBytes, toolNamespace?.Count ?? 0, toolNamespace?.FilteredCount ?? 0, id, model, details ?? new RequestDetails(context.Request.Method, "/" + endpoint, cloud ? "Cloud" : "Transparent", null, null, null, null, null));
        _log.LogInformation("{Id} request route={Route} length={Length}", id, cloud ? "cloud" : "local", forwardedBytes);

        void FirstBody()
        {
            if (firstBodyMs is not null)
                return;

            firstBodyMs = clock.ElapsedMilliseconds;
            _statistics.FirstBody(id, firstBodyMs.Value);
            _log.LogInformation("{Id} first body ms={Ms}", id, firstBodyMs.Value);
        }

        var capture = _captures?.Begin(id, cloud, context.Request.Method, endpoint, model, settings.ToolProfile, settings.NamespaceMode);
        var responseBody = context.Response.Body;
        try
        {
            if (capture is not null)
            {
                capture.CaptureRequests(context.Request.Headers, originalBody ?? body, body);
                if (!HttpMethods.IsPost(context.Request.Method))
                    capture.CompleteRequest();
                context.Response.Body = new CaptureStream(responseBody, write: capture.CaptureReturned);
            }
            using var request = CreateRequest(context, destination, cloud, body, capture);
            if (!cloud)
                BackendAuthorization.Apply(request, _configuration.BackendApiKey);
            capture?.CaptureForwardedHeaders(request);
            using var client = _clientFactory.CreateClient("backend");
            using var firstByte = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var timeoutSeconds = cloud ? settings.CloudFirstByteTimeoutSeconds : settings.FirstByteTimeoutSeconds;
            if (timeoutSeconds > 0)
                firstByte.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, firstByte.Token);
            capture?.CaptureUpstreamHeaders(response);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                errorKind = "UnexpectedRedirect";
                await BridgeResponse.FailAsync(context, 502, "Unexpected upstream redirect.");
                return;
            }

            CopyResponseHeaders(context, response, cloud);
            _statistics.Headers(id, context.Response.StatusCode, clock.ElapsedMilliseconds);
            _log.LogInformation("{Id} headers status={Status} ms={Ms}", id, context.Response.StatusCode, clock.ElapsedMilliseconds);

            var mappedResponse = !cloud && response.IsSuccessStatusCode && toolNamespace is { Count: > 0 };
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            var isSse = string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
            if (mappedResponse && (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)) ||
                (!isSse && !string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))))
            {
                throw new IOException("Unexpected mapped response content type or encoding.");
            }

            // Validate mapped JSON before committing headers. SSE must retain streaming delivery.
            if (!mappedResponse || isSse)
                await context.Response.StartAsync(cancellationToken);

            await using var upstreamStream = await response.Content.ReadAsStreamAsync(firstByte.Token);
            if (!mappedResponse && response.IsSuccessStatusCode && response.Content.Headers.ContentEncoding.All(value => value.Equals("identity", StringComparison.OrdinalIgnoreCase)) &&
                (isSse || string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)))
                observer = new InferenceMetricsObserver(isSse);
            void Observe(ReadOnlySpan<byte> bytes)
            {
                capture?.CaptureUpstream(bytes);
                observer?.Observe(bytes);
            }
            var stream = capture is null && observer is null ? upstreamStream : new CaptureStream(upstreamStream, read: Observe);
            if (mappedResponse)
            {
                void Diagnostic(string message) => _log.LogInformation("{Compatibility}", message);
                received = isSse
                    ? await toolNamespace!.CopySseAsync(stream, context.Response.Body, firstByte, cancellationToken, FirstBody, Diagnostic)
                    : await toolNamespace!.CopyJsonAsync(stream, context.Response.Body, firstByte, cancellationToken, FirstBody, Diagnostic);
            }
            else
            {
                received = await CopyResponseAsync(stream, context.Response.Body, firstByte, cancellationToken, FirstBody);
            }

            capture?.CompleteResponse();
            observer?.Complete();
            outcome = response.IsSuccessStatusCode ? ForwardOutcome.Completed : ForwardOutcome.HttpError;
            _log.LogInformation("{Id} complete bytes={Bytes} ms={Ms}", id, received, clock.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = ForwardOutcome.Cancelled;
            errorKind = "ClientDisconnected";
            _log.LogInformation("{Id} client disconnected ms={Ms}", id, clock.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            outcome = ForwardOutcome.TimedOut;
            errorKind = "FirstByteTimeout";
            _log.LogWarning("{Id} upstream cancelled or timed out ms={Ms}", id, clock.ElapsedMilliseconds);
            await BridgeResponse.FailAsync(context, 504, "Upstream first-byte timeout.");
        }
        catch (Exception exception)
        {
            outcome = cancellationToken.IsCancellationRequested ? ForwardOutcome.Cancelled : ForwardOutcome.Failed;
            errorKind = exception.GetType().Name;
            _log.LogWarning("{Id} upstream failure type={Type} ms={Ms}", id, exception.GetType().Name, clock.ElapsedMilliseconds);
            await BridgeResponse.FailAsync(context, 502, "Upstream connection failed.");
        }
        finally
        {
            if (capture is not null)
            {
                capture.Finish(outcome.ToString(), context.Response.Headers);
                context.Response.Body = responseBody;
            }
            var recordHistory = _captures?.Settings.Mode != "Disabled";
            var finished = _statistics.Finish(cloud, outcome, clock.ElapsedMilliseconds, firstBodyMs, received, toolNamespace?.RestoredCallCount ?? 0, id, toolNamespace?.ReportedMetrics ?? observer?.Metrics, recordHistory, outcome == ForwardOutcome.Cancelled ? null : context.Response.StatusCode, errorKind);
            if (recordHistory && finished is not null)
                _history?.Record(finished);
            observer?.Dispose();
        }
    }

    private static HttpRequestMessage CreateRequest(HttpContext context, Uri destination, bool cloud, ReadOnlyMemory<byte>? body, TrafficCapture? capture)
    {
        var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), destination);
        try
        {
            if (cloud)
            {
                foreach (var header in context.Request.Headers)
                {
                    var name = header.Key.ToLowerInvariant();
                    if (name is "authorization" or "chatgpt-account-id" or "accept" or "user-agent" or "originator" or "openai-beta" or "session_id" or "conversation_id" or "version" or "openai-organization" or "openai-project" ||
                        name.StartsWith("x-codex-", StringComparison.Ordinal) || name.StartsWith("x-openai-", StringComparison.Ordinal))
                    {
                        request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
                    }
                }
            }
            else if (context.Request.Headers.TryGetValue("Accept", out var accept))
            {
                request.Headers.TryAddWithoutValidation("Accept", accept.ToString());
            }

            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            if (HttpMethods.IsPost(context.Request.Method))
            {
                request.Content = body is null ? new StreamContent(capture is null ? context.Request.Body : new CaptureStream(context.Request.Body, read: capture.CaptureRequestChunk, endOfRead: capture.CompleteRequest)) : new ReadOnlyMemoryContent(body.Value);
                if (context.Request.ContentType is { } contentType)
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                if (body is null && context.Request.ContentLength is long length)
                    request.Content.Headers.ContentLength = length;
                if (body is null && context.Request.Headers.TryGetValue("Content-Encoding", out var encoding))
                    request.Content.Headers.TryAddWithoutValidation("Content-Encoding", encoding.ToString());
            }

            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private static void CopyResponseHeaders(HttpContext context, HttpResponseMessage response, bool cloud)
    {
        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var header in response.Content.Headers)
        {
            if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase))
                context.Response.Headers[header.Key] = header.Value.ToArray();
        }

        foreach (var header in response.Headers)
        {
            var name = header.Key.ToLowerInvariant();
            if (name is "retry-after" or "x-request-id" || (cloud && (name.StartsWith("x-codex-", StringComparison.Ordinal) || name.StartsWith("x-ratelimit-", StringComparison.Ordinal))))
                context.Response.Headers[header.Key] = header.Value.ToArray();
        }

        context.Response.Headers.CacheControl = "no-store";
    }

    private static async Task<long> CopyResponseAsync(Stream source, Stream destination, CancellationTokenSource firstByte, CancellationToken cancellationToken, Action onFirstBody)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BridgeLimits.BufferBytes);
        long received = 0;
        try
        {
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(0, BridgeLimits.BufferBytes), received == 0 ? firstByte.Token : cancellationToken);
                firstByte.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0)
                    return received;
                if (received == 0)
                    onFirstBody();

                received += count;
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                await destination.FlushAsync(cancellationToken);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Host.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class RoutingTests
{
    [Fact]
    public async Task SharedCloudRequestsBypassLocalAdapterAsync()
    {
        using var fixture = new RoutingFixture("""{"object":"response","output":[]}""");
        const string payload = """{"model":"cloud:test", "input":"test", "reasoning":{"effort":"medium"},"tools":[{"type":"namespace","name":"goals","tools":[{"type":"function","name":"update_goal"}]}]}""";
        var context = CreateContext(payload);
        context.Request.Headers["Authorization"] = "Bearer fixture-only";
        context.Request.Headers["ChatGPT-Account-Id"] = "fixture-account";
        context.Request.Headers["Cookie"] = "test=private";
        await fixture.Router.RouteAsync(context, "responses");

        Assert.Equal(HttpStatusCode.OK, (HttpStatusCode)context.Response.StatusCode);
        Assert.Equal("https://chatgpt.com/backend-api/codex/responses", fixture.Handler.Destination?.AbsoluteUri);
        Assert.Equal(payload, fixture.Handler.Body);
        Assert.Equal("Bearer fixture-only", fixture.Handler.Authorization);
        Assert.True(fixture.Handler.HasAccountHeader);
        Assert.False(fixture.Handler.HasCookie);
        Assert.Equal(1L, fixture.Statistics.Snapshot("All", "Coding").Cloud.Completed);
    }

    [Fact]
    public async Task SharedLocalRequestsFilterAndRestoreNamespacedToolsAsync()
    {
        using var fixture = new RoutingFixture("""{"object":"response","output":[{"type":"function_call","name":"goals__update_goal","call_id":"test-call","arguments":"{}"}]}""");
        const string payload = """{"model":"qwen4:test","input":[],"reasoning":{"effort":"none"},"tools":[{"type":"namespace","name":"goals","tools":[{"type":"function","name":"update_goal"}]},{"type":"namespace","name":"mcp__other","tools":[{"type":"function","name":"hidden"}]}]}""";
        var context = CreateContext(payload);
        context.Request.Headers["Authorization"] = "Bearer fixture-only";
        context.Request.Headers["ChatGPT-Account-Id"] = "fixture-account";
        await fixture.Router.RouteAsync(context, "responses");

        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal("http://127.0.0.1:47100/v1/responses", fixture.Handler.Destination?.AbsoluteUri);
        Assert.Null(fixture.Handler.Authorization);
        Assert.False(fixture.Handler.HasAccountHeader);
        using var sent = JsonDocument.Parse(fixture.Handler.Body!);
        Assert.Equal("off", sent.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
        var tools = sent.RootElement.GetProperty("tools");
        Assert.Equal(1, tools.GetArrayLength());
        Assert.Equal("goals__update_goal", tools[0].GetProperty("name").GetString());
        using var received = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        var call = received.RootElement.GetProperty("output")[0];
        Assert.Equal("goals", call.GetProperty("namespace").GetString());
        Assert.Equal("update_goal", call.GetProperty("name").GetString());
        Assert.Equal("test-call", call.GetProperty("call_id").GetString());
        Assert.Equal(1L, fixture.Statistics.Snapshot("All", "Coding").Local.Completed);
    }

    [Fact]
    public async Task DuplicateModelAndUnknownModelAreRejectedBeforeForwardingAsync()
    {
        using var fixture = new RoutingFixture("{}");
        foreach (var payload in new[] { """{"model":"qwen4:test","Model":"cloud:test"}""", """{"model":"unknown"}""" })
        {
            var context = CreateContext(payload);
            await fixture.Router.RouteAsync(context, "responses");
            Assert.Equal(400, context.Response.StatusCode);
        }
        Assert.Null(fixture.Handler.Destination);
    }

    private static DefaultHttpContext CreateContext(string payload)
    {
        var context = new DefaultHttpContext();
        var bytes = Encoding.UTF8.GetBytes(payload);
        context.Request.Method = "POST";
        context.Request.ContentType = "application/json";
        context.Request.ContentLength = bytes.Length;
        context.Request.Body = new MemoryStream(bytes);
        context.Response.Body = new MemoryStream();
        return context;
    }

    private sealed class RoutingFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("bridge-routing-");
        public RecordingHandler Handler
        {
            get;
        }
        public SharedRequestRouter Router
        {
            get;
        }
        public BridgeStatistics Statistics { get; } = new();

        public RoutingFixture(string response)
        {
            File.WriteAllText(Path.Combine(_directory.FullName, "state.json"), JsonSerializer.Serialize(new
            {
                route = new string('a', 64),
                localModels = new[] { "qwen4:test" }
            }));
            File.WriteAllText(Path.Combine(_directory.FullName, "models.json"), """{"models":[{"slug":"qwen4:test"},{"slug":"cloud:test"}]}""");
            var catalog = BridgeCatalog.LoadDirectory(_directory.FullName, false);
            var settings = new RuntimeSettings("All", "Coding", 1800, 600, false);
            var configuration = new BridgeConfiguration(47110, new Uri("http://127.0.0.1:47100/v1/"), false, settings);
            Handler = new RecordingHandler(response);
            var forwarder = new BridgeForwarder(configuration, new RecordingClientFactory(Handler), NullLoggerFactory.Instance, Statistics);
            Router = new SharedRequestRouter(new CatalogStore(catalog), new RuntimeSettingsStore(settings), forwarder, NullLoggerFactory.Instance);
        }

        public void Dispose()
        {
            Handler.Dispose();
            _directory.Delete(recursive: true);
        }
    }

    private sealed class RecordingClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public RecordingClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _response;
        public Uri? Destination
        {
            get; private set;
        }
        public string? Body
        {
            get; private set;
        }
        public string? Authorization
        {
            get; private set;
        }
        public bool HasAccountHeader
        {
            get; private set;
        }
        public bool HasCookie
        {
            get; private set;
        }

        public RecordingHandler(string response) => _response = response;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Destination = request.RequestUri;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Authorization = request.Headers.Authorization?.ToString();
            HasAccountHeader = request.Headers.Contains("ChatGPT-Account-Id");
            HasCookie = request.Headers.Contains("Cookie");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_response, Encoding.UTF8, "application/json") };
        }
    }
}

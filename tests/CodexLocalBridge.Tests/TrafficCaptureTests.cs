using System.Text;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Inspection;
using CodexLocalBridge.Host.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class TrafficCaptureTests
{
    [Fact]
    public void CaptureIsOptInAndCloudRequiresAllMode()
    {
        var store = new TrafficCaptureStore();
        Assert.Null(store.Begin("first", false, "POST", "responses", "local", "Coding", "All"));
        store.Update(new CaptureSettings("Local", 65536, 2));
        Assert.Null(store.Begin("cloud", true, "POST", "responses", "cloud", "Coding", "All"));
        Assert.NotNull(store.Begin("local", false, "POST", "responses", "local", "Coding", "All"));
        store.Update(new CaptureSettings("All", 65536, 2));
        Assert.NotNull(store.Begin("cloud", true, "POST", "responses", "cloud", "Coding", "All"));
        Assert.Throws<ArgumentException>(() => store.Update(new CaptureSettings("All", 2097152, 32)));
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("All")]
    [InlineData("Metadata")]
    [InlineData("Disabled")]
    public void CaptureSettingsSurviveRestartWithoutPersistingBodies(string mode)
    {
        var directory = Directory.CreateTempSubdirectory("bridge-capture-");
        try
        {
            var path = Path.Combine(directory.FullName, "capture.json");
            var settings = new CaptureSettings(mode, 65536, 3);
            var store = new TrafficCaptureStore(path);
            Assert.Equal(CaptureSettings.Default, store.Settings);
            store.Update(settings);
            var capture = store.Begin("first", false, "POST", "responses", "local", "Coding", "All");
            capture?.CaptureRequests(new HeaderDictionary(), "private-body"u8.ToArray(), "private-body"u8.ToArray());
            var restored = new TrafficCaptureStore(path);
            Assert.Equal(settings, restored.Settings);
            Assert.Null(restored.Get("first"));
            Assert.DoesNotContain("private-body", File.ReadAllText(path));
            restored.Clear();
            Assert.Equal(settings, new TrafficCaptureStore(path).Settings);
            Assert.Throws<ArgumentException>(() => restored.Update(new CaptureSettings("All", 2097152, 32)));
            Assert.Equal(settings, new TrafficCaptureStore(path).Settings);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"mode\":\"All\",\"maxBodyBytes\":2097152,\"retention\":32}")]
    [InlineData("{\"mode\":\"All\"}")]
    public void InvalidPersistedCaptureSettingsFallBackToMetadata(string content)
    {
        var directory = Directory.CreateTempSubdirectory("bridge-capture-");
        try
        {
            var path = Path.Combine(directory.FullName, "capture.json");
            File.WriteAllText(path, content);
            var store = new TrafficCaptureStore(path, NullLogger<TrafficCaptureStore>.Instance);
            Assert.Equal(CaptureSettings.Default, store.Settings);
            Assert.Null(store.Begin("first", false, "POST", "responses", "local", "Coding", "All"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CaptureLimitsPreserveObservedLengthAndRedactHeaders()
    {
        var store = new TrafficCaptureStore();
        store.Update(new CaptureSettings("Local", 65536, 1));
        var capture = store.Begin("first", false, "POST", "responses", "local", "Coding", "All")!;
        var headers = new HeaderDictionary { ["Authorization"] = "Bearer SECRET", ["Cookie"] = "secret", ["Content-Type"] = "application/json", ["ChatGPT-Account-Id"] = "secret" };
        var incoming = Encoding.UTF8.GetBytes("{\"original\":true}");
        var forwarded = Encoding.UTF8.GetBytes("{\"forwarded\":true}");
        capture.CaptureRequests(headers, incoming, forwarded);
        capture.CaptureUpstream(new byte[70000]);
        capture.CaptureReturned("returned"u8);
        capture.CompleteResponse();
        var snapshot = capture.Snapshot()!;
        Assert.Equal("[redacted]", snapshot.IncomingHeaders["Authorization"]);
        Assert.Equal("[redacted]", snapshot.IncomingHeaders["Cookie"]);
        Assert.Equal("[redacted]", snapshot.IncomingHeaders["ChatGPT-Account-Id"]);
        Assert.Equal("application/json", snapshot.IncomingHeaders["Content-Type"]);
        Assert.Equal(Encoding.UTF8.GetString(incoming), snapshot.Incoming.Text);
        Assert.Equal(Encoding.UTF8.GetString(forwarded), snapshot.Forwarded.Text);
        Assert.True(snapshot.Upstream.Truncated);
        Assert.Equal(70000, snapshot.Upstream.ObservedBytes);
        Assert.Equal(65536, snapshot.Upstream.CapturedBytes);
        Assert.Null(store.Begin("second", false, "POST", "responses", "local", "Coding", "All"));
        capture.Finish("Completed", new HeaderDictionary());
        Assert.NotNull(store.Begin("second", false, "POST", "responses", "local", "Coding", "All"));
        Assert.Null(store.Get("first"));
        store.Clear();
        Assert.Null(store.Get("second"));
    }

    [Fact]
    public async Task CaptureStreamDoesNotModifyReadOrWrittenBytes()
    {
        using var input = new MemoryStream("hello"u8.ToArray());
        using var output = new MemoryStream();
        using var observedRead = new MemoryStream();
        using var observedWrite = new MemoryStream();
        using var source = new CaptureStream(input, read: observedRead.Write);
        using var destination = new CaptureStream(output, write: observedWrite.Write);
        await source.CopyToAsync(destination, TestContext.Current.CancellationToken);
        Assert.Equal("hello"u8.ToArray(), output.ToArray());
        Assert.Equal(output.ToArray(), observedRead.ToArray());
        Assert.Equal(output.ToArray(), observedWrite.ToArray());
    }

    [Fact]
    public void UsageObserverHandlesSplitSseFramesWithoutChangingPayloads()
    {
        var data = Encoding.UTF8.GetBytes("data: {\"type\":\"response.completed\",\"response\":{\"usage\":{\"input_tokens\":10,\"output_tokens\":7,\"total_tokens\":17,\"output_tokens_details\":{\"reasoning_tokens\":3}}}}\r\n\r\n");
        using var observer = new InferenceMetricsObserver(true);
        for (var index = 0; index < data.Length; index++)
            observer.Observe(data.AsSpan(index, 1));
        observer.Complete();
        Assert.Equal(10, observer.Metrics!.InputTokens);
        Assert.Equal(3, observer.Metrics.ReasoningTokens);
    }

    [Fact]
    public void RequestMetadataPersistsWithoutPayloads()
    {
        var directory = Directory.CreateTempSubdirectory("bridge-history-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.json");
            using var history = new RequestHistoryStore(NullLogger<RequestHistoryStore>.Instance, path);
            var statistics = new BridgeStatistics();
            statistics.Begin(false, 10, 5, 1, 0, "id", "model");
            var request = statistics.Finish(false, ForwardOutcome.Completed, 100, 50, 20, 1, "id")!;
            history.Record(request);
            history.Persist();
            using var restored = new RequestHistoryStore(NullLogger<RequestHistoryStore>.Instance, path);
            Assert.Equal("id", restored.Snapshot().Single().Id);
            restored.Clear();
            using var cleared = new RequestHistoryStore(NullLogger<RequestHistoryStore>.Instance, path);
            Assert.Empty(cleared.Snapshot());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

using System.Text;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Dashboard;
using CodexLocalBridge.Host.Telemetry;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class TelemetryTests
{
    [Fact]
    public void BackendStatusOnlyExposesModelAndState()
    {
        var models = BackendMonitor.ParseRunning(Encoding.UTF8.GetBytes("""{"running":[{"model":"qwen4:test","state":"ready","cmd":"private command","proxy":"private address"}]}"""));
        var model = Assert.Single(models);
        Assert.Equal("qwen4:test", model.Model);
        Assert.Equal("ready", model.State);
        Assert.Empty(BackendMonitor.ParseRunning(Encoding.UTF8.GetBytes("""{"running":[]}""")));
    }

    [Fact]
    public void NvidiaSamplePreservesMissingFields()
    {
        var gpus = SystemMetricsReader.ParseGpuOutput("Test GPU, 12288, 10857, 55, 62, [N/A]\n");
        var gpu = Assert.Single(gpus);
        Assert.Equal(12288.0, gpu.MemoryTotalMiB);
        Assert.Equal(10857.0, gpu.MemoryUsedMiB);
        Assert.Null(gpu.PowerWatts);
    }

    [Fact]
    public void OnlyStructuredInferenceUsageIsCaptured()
    {
        var metrics = InferenceMetrics.TryRead("""{"type":"response.completed","response":{"usage":{"input_tokens":150,"output_tokens":20,"total_tokens":170,"input_tokens_details":{"cached_tokens":100}},"timings":{"prompt_per_second":512.4,"predicted_per_second":44.3}}}""");
        Assert.NotNull(metrics);
        Assert.Equal(150L, metrics.InputTokens);
        Assert.Equal(20L, metrics.OutputTokens);
        Assert.Equal(100L, metrics.CachedTokens);
        Assert.Equal(44.3, metrics.GenerationTokensPerSecond);
        Assert.Null(InferenceMetrics.TryRead("""{"type":"response.output_text.delta","delta":"usage"}"""));
        Assert.Null(InferenceMetrics.TryRead("""{"object":"response","usage":null}"""));
    }

    [Fact]
    public void RecentHistoryIsBoundedAndInFlightStagesAreTracked()
    {
        var stats = new BridgeStatistics();
        stats.Begin(false, 100, 25, 9, 15, "first", "qwen4:test");
        stats.Headers("first", 200, 3);
        stats.FirstBody("first", 10);
        var active = Assert.Single(stats.Snapshot("All", "Coding").ActiveRequests);
        Assert.Equal("Receiving response", active.Status);
        Assert.Equal(10L, active.FirstBodyMs);
        stats.Finish(false, ForwardOutcome.Completed, 20, 10, 5, 1, "first");
        for (var index = 0; index < 105; index++)
        {
            var id = $"request-{index}";
            stats.Begin(false, 100, 25, 9, 15, id);
            stats.Finish(false, ForwardOutcome.Completed, 20, 10, 5, 1, id);
        }
        var snapshot = stats.Snapshot("All", "Coding");
        Assert.Empty(snapshot.ActiveRequests);
        Assert.Equal(106L, snapshot.Local.Completed);
        Assert.Equal(100, snapshot.RecentRequests.Count);
        Assert.Equal("request-104", snapshot.RecentRequests[0].Id);
    }

    [Fact]
    public void ProbeRequiresGenuineStructuredFunctionIdentity()
    {
        var valid = Encoding.UTF8.GetBytes("""{"output":[{"type":"function_call","namespace":"goals","name":"update_goal","call_id":"probe","arguments":"{\"value\":\"hello\"}"}]}""");
        Assert.True(DashboardProbe.ValidateResponse(valid, "goals", "update_goal"));
        Assert.False(DashboardProbe.ValidateResponse(valid, "multi_agent_v1", "send_input"));
        Assert.False(DashboardProbe.ValidateResponse(Encoding.UTF8.GetBytes("""{"output":[{"type":"message","content":"success"}]}"""), "goals", "update_goal"));
    }
}

using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class BridgeRuntimeTests
{
    [Fact]
    public async Task RequestBufferAndStatisticsRemainCompatibleAsync()
    {
        static void Check(bool ok, string error)
        {
            if (!ok)
                throw new Exception(error);
        }
        byte[] source = [1, 2, 3, 4];
        using var known = new MemoryStream(source);
        var bytes = await RequestBuffer.ReadAsync(known, source.Length, 4, CancellationToken.None);
        Check(bytes.ToArray().SequenceEqual(source), "Exact-length request read failed.");
        using var unknown = new MemoryStream(source);
        bytes = await RequestBuffer.ReadAsync(unknown, null, 4, CancellationToken.None);
        Check(bytes.ToArray().SequenceEqual(source), "Unknown-length request read failed.");
        using var over = new MemoryStream(source);
        try
        {
            await RequestBuffer.ReadAsync(over, null, 3, CancellationToken.None);
            throw new Exception("Oversized body accepted.");
        }
        catch (RequestTooLargeException) { }
        using var hinted = new MemoryStream(source);
        try
        {
            await RequestBuffer.ReadAsync(hinted, 4, 3, CancellationToken.None);
            throw new Exception("Oversized length accepted.");
        }
        catch (RequestTooLargeException) { }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var stream = new MemoryStream(source);
        try
        {
            await RequestBuffer.ReadAsync(stream, 4, 4, cancelled.Token);
            throw new Exception("Cancelled body accepted.");
        }
        catch (OperationCanceledException) { }
        var stats = new BridgeStatistics();
        stats.Begin(false, 100, 25, 9, 15);
        stats.Begin(true, 12, 12, 0, 0);
        stats.Begin(false, 100, 25, 9, 15);
        stats.Finish(false, ForwardOutcome.Completed, 10, 4, 20, 1);
        stats.Finish(false, ForwardOutcome.Cancelled, 20, null, 0, 0);
        stats.Finish(true, ForwardOutcome.TimedOut, 30, null, 0, 0);
        var snap = System.Text.Json.JsonSerializer.SerializeToElement(stats.Snapshot("All", "Coding"), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var l = snap.GetProperty("local");
        var c = snap.GetProperty("cloud");
        Check(l.GetProperty("started").GetInt64() == 2 && l.GetProperty("active").GetInt64() == 0 && l.GetProperty("peakActive").GetInt64() == 2 &&
            l.GetProperty("completed").GetInt64() == 1 && l.GetProperty("cancelled").GetInt64() == 1 && l.GetProperty("forwardedKnownBytes").GetInt64() == 50 &&
            l.GetProperty("averageFirstBodyMs").GetDouble() == 4 && l.GetProperty("averageDurationMs").GetDouble() == 15 &&
            l.GetProperty("restoredCalls").GetInt64() == 1 && c.GetProperty("timedOut").GetInt64() == 1 && c.GetProperty("active").GetInt64() == 0,
            "Statistics isolation/accounting failed.");
        Console.WriteLine("Bounded request buffer and statistics self-tests passed.");
    }
}

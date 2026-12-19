namespace CodexLocalBridge.Core.Telemetry;

internal sealed record RouteStatisticsSnapshot
{
    public long Started
    {
        get; init;
    }
    public long Active
    {
        get; init;
    }
    public long PeakActive
    {
        get; init;
    }
    public long Completed
    {
        get; init;
    }
    public long UpstreamHttpErrors
    {
        get; init;
    }
    public long Failed
    {
        get; init;
    }
    public long TimedOut
    {
        get; init;
    }
    public long Cancelled
    {
        get; init;
    }
    public long OriginalKnownBytes
    {
        get; init;
    }
    public long ForwardedKnownBytes
    {
        get; init;
    }
    public long UnknownOriginalSizes
    {
        get; init;
    }
    public long UnknownForwardedSizes
    {
        get; init;
    }
    public long ResponseBytesOnFinishedCopies
    {
        get; init;
    }
    public long FirstBodySamples
    {
        get; init;
    }
    public double? AverageFirstBodyMs
    {
        get; init;
    }
    public double? AverageDurationMs
    {
        get; init;
    }
    public long NamespaceFunctionsOffered
    {
        get; init;
    }
    public long NamespacesFiltered
    {
        get; init;
    }
    public long RestoredCalls
    {
        get; init;
    }
}

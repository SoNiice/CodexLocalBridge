namespace CodexLocalBridge.Host.Telemetry;

internal sealed class TelemetrySampler : BackgroundService
{
    private readonly BackendMonitor _backendMonitor;
    private readonly SystemMetricsReader _systemMetrics = new();
    private long _lastDashboardAccess;
    private TelemetrySnapshot _snapshot = new(null, new HardwareSnapshot(null, null, null, [], "unavailable"), new BackendSnapshot(null, false, [], "Not sampled"));

    public TelemetrySampler(BackendMonitor backendMonitor)
    {
        _backendMonitor = backendMonitor;
    }

    public TelemetrySnapshot Snapshot => Volatile.Read(ref _snapshot);

    public void Touch() => Interlocked.Exchange(ref _lastDashboardAccess, Environment.TickCount64);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        try
        {
            do
            {
                var lastAccess = Interlocked.Read(ref _lastDashboardAccess);
                if (lastAccess == 0 || Environment.TickCount64 - lastAccess > 30000)
                    continue;

                var hardware = _systemMetrics.ReadAsync(stoppingToken);
                var backend = _backendMonitor.ReadAsync(stoppingToken);
                await Task.WhenAll(hardware, backend);
                Volatile.Write(ref _snapshot, new TelemetrySnapshot(DateTimeOffset.UtcNow, await hardware, await backend));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

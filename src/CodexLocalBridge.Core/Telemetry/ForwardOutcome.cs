namespace CodexLocalBridge.Core.Telemetry;

internal enum ForwardOutcome
{
    Completed,
    HttpError,
    Failed,
    TimedOut,
    Cancelled
}

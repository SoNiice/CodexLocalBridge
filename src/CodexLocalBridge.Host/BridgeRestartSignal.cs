namespace CodexLocalBridge.Host;

internal sealed class BridgeRestartSignal
{
    private TaskCompletionSource<bool> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Request() => _pending.TrySetResult(true);

    public Task WaitAsync() => _pending.Task;

    public void Reset() => _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

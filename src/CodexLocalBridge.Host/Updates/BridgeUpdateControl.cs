namespace CodexLocalBridge.Host.Updates;

internal sealed class BridgeUpdateControl
{
    private TaskCompletionSource<string>? _apply;

    public void RequestApply(string stagingPath)
    {
        (_apply ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(stagingPath);
    }

    public Task<string> WaitApplyAsync() => (_apply ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
}

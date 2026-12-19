namespace CodexLocalBridge.Host.Backend;

internal sealed class BackendMaintenance
{
    private readonly object _sync = new();
    private int _requests;
    private bool _maintenance;

    public IDisposable? TryEnterRequest()
    {
        lock (_sync)
        {
            if (_maintenance)
                return null;
            _requests++;
            return new Lease(LeaveRequest);
        }
    }

    public IDisposable Enter()
    {
        lock (_sync)
        {
            if (_maintenance)
                throw new InvalidOperationException("Another llama-swap operation is running.");
            if (_requests != 0)
                throw new InvalidOperationException("Wait until active bridge requests finish before changing llama-swap.");
            _maintenance = true;
            return new Lease(LeaveMaintenance);
        }
    }

    private void LeaveRequest()
    {
        lock (_sync)
            _requests--;
    }

    private void LeaveMaintenance()
    {
        lock (_sync)
            _maintenance = false;
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}

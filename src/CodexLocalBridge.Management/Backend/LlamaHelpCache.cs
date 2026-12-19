namespace CodexLocalBridge.Management.Backend;

internal sealed class LlamaHelpCache
{
    private readonly object _sync = new();
    private string? _executable;
    private (long Length, DateTimeOffset Modified) _stamp;
    private LlamaHelpResult? _result;

    public async Task<LlamaHelpResult> ReadAsync(string executable, bool refresh, Func<string, CancellationToken, Task<string>> read, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        lock (_sync)
        {
            if (!refresh && IsCurrent(executable))
                return _result! with
                {
                    Cached = true
                };
        }
        var text = await read(executable, cancellationToken);
        var result = new LlamaHelpResult(text, LlamaHelpParser.Parse(text), false, DateTimeOffset.UtcNow);
        lock (_sync)
        {
            _executable = executable;
            _result = result;
            var file = new FileInfo(executable);
            _stamp = file.Exists ? (file.Length, file.LastWriteTimeUtc) : (0, DateTimeOffset.MinValue);
        }
        return result;
    }

    private bool IsCurrent(string executable) => _result is not null
        && string.Equals(_executable, executable, StringComparison.Ordinal)
        && new FileInfo(executable) is { Exists: true } file
        && (file.Length, file.LastWriteTimeUtc) == _stamp;
}

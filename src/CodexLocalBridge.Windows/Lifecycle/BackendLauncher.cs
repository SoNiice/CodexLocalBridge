using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using CodexLocalBridge.Host.Persistence;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Windows.Lifecycle;

internal sealed class BackendLauncher : IAsyncDisposable
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly string _settingsPath = Path.Combine(AppPaths.Settings, "backend-launch.json");
    private Process? _owned;
    private Task? _drain;

    public BackendLauncher()
    {
        Settings = BackendLaunchSettings.Default;
        if (!File.Exists(_settingsPath))
            return;
        try
        {
            Settings = JsonSerializer.Deserialize<BackendLaunchSettings>(AtomicFile.Read(_settingsPath, 8192), _json) ?? BackendLaunchSettings.Default;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            BridgeFileLogger.StartupFailure("llama-swap launch settings could not be loaded (" + exception.GetType().Name + ").");
        }
    }

    public BackendLaunchSettings Settings
    {
        get; private set;
    }
    public bool OwnsRunningBackend
    {
        get
        {
            try
            {
                return _owned is { HasExited: false };
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public void Update(BackendLaunchSettings settings)
    {
        settings.Validate();
        AtomicFile.Write(_settingsPath, JsonSerializer.SerializeToUtf8Bytes(settings, _json));
        Settings = settings;
    }

    public async Task<string> StartAsync(Uri backend)
    {
        if (await IsReachableAsync(backend))
            return "llama-swap already reachable; using existing instance";
        if (OwnsRunningBackend)
            return "Bridge-started llama-swap is starting";
        var running = Process.GetProcessesByName("llama-swap");
        try
        {
            if (running.Length > 0)
                return "Existing llama-swap process detected; not launching another";
        }
        finally
        {
            foreach (var process in running)
                process.Dispose();
        }

        Settings.Validate();
        await ReleaseExitedAsync();
        var start = new ProcessStartInfo
        {
            FileName = Settings.Executable!,
            WorkingDirectory = Path.GetDirectoryName(Settings.Executable!)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-config");
        start.ArgumentList.Add(Settings.Configuration!);
        start.ArgumentList.Add("-listen");
        start.ArgumentList.Add("127.0.0.1:" + backend.Port);
        _owned = Process.Start(start) ?? throw new InvalidOperationException("Could not start llama-swap.");
        _drain = DrainAsync(_owned);
        using var readiness = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!readiness.IsCancellationRequested)
        {
            if (_owned.HasExited)
                throw new InvalidOperationException($"llama-swap exited during startup (code {_owned.ExitCode}). Check the selected configuration.");
            if (await IsReachableAsync(backend))
                return "llama-swap running and reachable";
            try
            {
                await Task.Delay(250, readiness.Token);
            }
            catch (OperationCanceledException) when (readiness.IsCancellationRequested)
            {
                break;
            }
        }
        return "llama-swap launched; readiness is still pending";
    }

    public async Task<string> RestartAsync(Uri backend)
    {
        if (!OwnsRunningBackend)
            throw new InvalidOperationException("Only a bridge-started llama-swap can be restarted.");
        Settings.Validate();
        await StopAsync();
        return await StartAsync(backend);
    }

    public async Task StopAsync()
    {
        if (_owned is null)
            return;
        if (!_owned.HasExited)
        {
            try
            {
                _owned.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (_owned.HasExited)
            {
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await _owned.WaitForExitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new InvalidOperationException("The bridge-started llama-swap did not stop in time. No replacement was launched.");
            }
        }
        await ReleaseExitedAsync();
    }

    private async Task ReleaseExitedAsync()
    {
        var process = _owned;
        if (process is null)
            return;
        if (!process.HasExited)
            throw new InvalidOperationException("The bridge-started llama-swap is still running.");
        if (_drain is not null)
        {
            try
            {
                await _drain.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
                process.StandardOutput.Dispose();
                process.StandardError.Dispose();
            }
        }
        _owned = null;
        _drain = null;
        process.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    public static async Task<bool> IsReachableAsync(Uri backend)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(backend.Host, backend.Port, timeout.Token);
            return true;
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task DrainAsync(Process process)
    {
        try
        {
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null), process.StandardError.BaseStream.CopyToAsync(Stream.Null));
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
    }
}

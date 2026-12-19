using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using CodexLocalBridge.Host;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Persistence;
using CodexLocalBridge.Host.Updates;
using CodexLocalBridge.Management.Persistence;
using CodexLocalBridge.Windows.Lifecycle;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace CodexLocalBridge.Windows.Tray;

internal sealed class BridgeTrayContext : ApplicationContext
{
    private readonly string[] _args;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly TrayMenuStyle _style;
    private readonly Bitmap _headingImage;
    private readonly Icon _icon;
    private readonly System.Windows.Forms.Timer _startup;
    private readonly System.Windows.Forms.Timer _updatePoll;
    private readonly BackendLauncher _backend = new();
    private readonly ToolStripMenuItem _status = new("Bridge: starting") { Name = "BridgeStatus", Enabled = false };
    private readonly ToolStripMenuItem _backendStatus = new("llama-swap: unknown") { Name = "BackendStatus", Enabled = false };
    private readonly ToolStripMenuItem _dashboard;
    private readonly ToolStripMenuItem _autostart;
    private readonly ToolStripMenuItem _backendAutostart;
    private readonly ToolStripMenuItem _startBackend;
    private readonly ToolStripMenuItem _stopBackend;
    private readonly ToolStripMenuItem _restartBackend;
    private readonly ToolStripMenuItem _checkUpdates;
    private readonly ToolStripMenuItem _updateItem;
    private readonly ToolStripMenuItem _exit;
    private WebApplication? _application;
    private string? _notifiedUpdateVersion;
    private bool _busy;
    private bool _backendReachable;

    public BridgeTrayContext(string[] args)
    {
        _args = args;
        using var iconStream = typeof(BridgeTrayContext).Assembly.GetManifestResourceStream("CodexLocalBridge.Windows.bridge.ico")!;
        using var original = new Icon(iconStream);
        _icon = (Icon)original.Clone();
        _dashboard = new ToolStripMenuItem("Open dashboard", null, (_, _) => OpenDashboard());
        _autostart = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutostart());
        _backendAutostart = new ToolStripMenuItem("Start llama-swap automatically", null, (_, _) => ToggleBackendAutostart());
        _startBackend = new ToolStripMenuItem("Start llama-swap", null, async (_, _) => await RunAsync(StartBackendAsync));
        _stopBackend = new ToolStripMenuItem("Stop llama-swap", null, async (_, _) => await RunAsync(StopBackendAsync));
        _restartBackend = new ToolStripMenuItem("Restart llama-swap", null, async (_, _) => await RunAsync(RestartBackendAsync));
        _checkUpdates = new ToolStripMenuItem("Check for updates", null, async (_, _) => await RunAsync(CheckUpdatesAsync)) { Name = "TrayCheckUpdates" };
        _updateItem = new ToolStripMenuItem("Install update", null, async (_, _) => await RunAsync(InstallUpdateAsync)) { Name = "TrayUpdate", Visible = false };
        _exit = new ToolStripMenuItem("Exit", null, async (_, _) => await RunAsync(ExitAsync));
        _exit.Name = "TrayExit";
        var backendMenu = new ToolStripMenuItem("llama-swap");
        var configureBackend = new ToolStripMenuItem("Configure llama-swap…", null, (_, _) => ConfigureBackend());
        var logs = new ToolStripMenuItem("Open logs folder", null, (_, _) => OpenLogs());
        _headingImage = _icon.ToBitmap();
        var heading = new ToolStripMenuItem($"Codex Local Bridge {Version()}", _headingImage) { Name = "TrayHeading", Enabled = false };
        backendMenu.DropDownItems.AddRange([_backendStatus, new ToolStripSeparator(), configureBackend, _startBackend, _stopBackend, _restartBackend, new ToolStripSeparator(), _backendAutostart]);
        _menu = new ContextMenuStrip();
        _menu.Items.AddRange([heading, _status, new ToolStripSeparator(), _dashboard, _checkUpdates, _updateItem, backendMenu, new ToolStripSeparator(), _autostart, logs, new ToolStripSeparator(), _exit]);
        _style = new TrayMenuStyle(_menu);
        _style.SetIcon(_dashboard, "dashboard");
        _style.SetIcon(backendMenu, "backend");
        _style.SetIcon(configureBackend, "settings");
        _style.SetIcon(_startBackend, "start");
        _style.SetIcon(_stopBackend, "stop");
        _style.SetIcon(_restartBackend, "restart");
        _style.SetIcon(logs, "folder");
        _style.SetIcon(_exit, "exit");
        _style.SetIcon(_updateItem, "restart");
        _style.Refresh();
        _menu.Opening += async (_, _) =>
        {
            _style.Refresh();
            configureBackend.Enabled = !_busy && !_backend.OwnsRunningBackend;
            await RefreshMenuAsync();
        };
        _tray = new NotifyIcon { Icon = _icon, Text = "Codex Local Bridge", ContextMenuStrip = _menu, Visible = true };
        _tray.DoubleClick += (_, _) => OpenDashboard();
        _startup = new System.Windows.Forms.Timer { Interval = 1 };
        _startup.Tick += async (_, _) =>
        {
            _startup.Stop();
            await RunAsync(StartAsync);
        };
        _updatePoll = new System.Windows.Forms.Timer { Interval = 60000 };
        _updatePoll.Tick += (_, _) => PollForUpdate();
        _updatePoll.Start();
        UpdateMenu();
        _startup.Start();
    }

    private BackendControl CreateBackendControl() => new(
        () => _backend.Settings.Configuration,
        () => _backend.OwnsRunningBackend,
        _backend.StartAsync,
        async () =>
        {
            await _backend.StopAsync();
            return "llama-swap stopped";
        },
        _backend.RestartAsync);

    private async Task StartAsync()
    {
        _status.Text = "Bridge: starting";
        var application = BridgeApplication.Build(_args, silent: true, backendControl: CreateBackendControl());
        try
        {
            await application.StartAsync();
            _application = application;
            _status.Visible = false;
            _tray.Text = "Codex Local Bridge — running";
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
        _ = WatchRestartAsync(application);
        _ = WatchUpdateApplyAsync(application);
        PollForUpdate();
        if (_backend.Settings.StartAutomatically)
            await StartBackendAsync();
    }

    private async Task WatchRestartAsync(WebApplication application)
    {
        try
        {
            var signal = application.Services.GetRequiredService<BridgeRestartSignal>();
            while (ReferenceEquals(_application, application))
            {
                await signal.WaitAsync();
                signal.Reset();
                if (!ReferenceEquals(_application, application))
                    break;
                await RestartHostAsync();
            }
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    private async Task RestartHostAsync()
    {
        _status.Text = "Bridge: restarting";
        _status.Visible = true;
        UpdateMenu();
        var application = BridgeApplication.Build(_args, silent: true, backendControl: CreateBackendControl());
        await StopHostAsync();
        try
        {
            await application.StartAsync();
            _application = application;
            _status.Visible = false;
            _tray.Text = "Codex Local Bridge — running";
            _ = WatchRestartAsync(application);
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
    }

    private async Task StopHostAsync()
    {
        var application = _application;
        _application = null;
        if (application is null)
            return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await application.StopAsync(deadline.Token);
        }
        finally
        {
            await application.DisposeAsync();
        }
    }

    private async Task StartBackendAsync()
    {
        var application = _application ?? throw new InvalidOperationException("Start the bridge first.");
        _backendStatus.Text = await BridgeApplication.BackendActionAsync(application, "start");
        await UpdateBackendReachabilityAsync(application);
    }

    private async Task StopBackendAsync()
    {
        var application = _application ?? throw new InvalidOperationException("Start the bridge first.");
        _backendStatus.Text = await BridgeApplication.BackendActionAsync(application, "stop");
        await UpdateBackendReachabilityAsync(application);
    }

    private async Task RestartBackendAsync()
    {
        var application = _application ?? throw new InvalidOperationException("Start the bridge first.");
        _backendStatus.Text = await BridgeApplication.BackendActionAsync(application, "restart");
        await UpdateBackendReachabilityAsync(application);
    }

    private async Task CheckUpdatesAsync()
    {
        var application = _application ?? throw new InvalidOperationException("Start the bridge first.");
        var updates = application.Services.GetRequiredService<GitHubUpdateService>();
        _checkUpdates.Text = "Checking for updates…";
        try
        {
            await updates.CheckAsync(CancellationToken.None);
            PollForUpdate();
            if (!updates.Snapshot().UpdateAvailable)
                _tray.ShowBalloonTip(4000, "No updates", "Codex Local Bridge is up to date.", ToolTipIcon.Info);
        }
        finally
        {
            _checkUpdates.Text = "Check for updates";
        }
    }

    private async Task InstallUpdateAsync()
    {
        var application = _application ?? throw new InvalidOperationException("Start the bridge first.");
        var updates = application.Services.GetRequiredService<GitHubUpdateService>();
        var control = application.Services.GetRequiredService<BridgeUpdateControl>();
        var staged = await updates.StageAsync(CancellationToken.None);
        control.RequestApply(staged);
    }

    private async Task WatchUpdateApplyAsync(WebApplication application)
    {
        var control = application.Services.GetRequiredService<BridgeUpdateControl>();
        var staging = await control.WaitApplyAsync();
        if (!ReferenceEquals(_application, application))
            return;
        _busy = true;
        try
        {
            EnsureIdle();
            using var maintenance = BridgeApplication.BeginBackendMaintenance(application);
            await StopHostAsync();
            await _backend.DisposeAsync();
            _tray.Visible = false;
            StartUpdateHelper(staging);
        }
        catch (Exception exception)
        {
            ReportError(exception);
            _busy = false;
            return;
        }
        ExitThread();
    }

    private void PollForUpdate()
    {
        var application = _application;
        if (application is null)
            return;
        var snapshot = application.Services.GetRequiredService<GitHubUpdateService>().Snapshot();
        if (snapshot.UpdateAvailable)
        {
            if (_notifiedUpdateVersion != snapshot.AvailableVersion)
            {
                _notifiedUpdateVersion = snapshot.AvailableVersion;
                _updateItem.Text = $"Install update v{snapshot.AvailableVersion}";
                _updateItem.Visible = true;
                _tray.ShowBalloonTip(10000, "Update available", $"Codex Local Bridge v{snapshot.AvailableVersion} is available. Right-click the tray icon and choose \"Install update\".", ToolTipIcon.Info);
            }
        }
        else if (_notifiedUpdateVersion is not null)
        {
            _notifiedUpdateVersion = null;
            _updateItem.Visible = false;
            _updateItem.Text = "Install update";
        }
        UpdateMenu();
    }

    private static void StartUpdateHelper(string stagingPath)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
            throw new InvalidOperationException("The update helper could not find the running executable.");
        Process.Start(new ProcessStartInfo(executable, $"--apply-update \"{stagingPath}\" {Environment.ProcessId}")
        {
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    private async Task ExitAsync()
    {
        EnsureIdle();
        using var maintenance = _application is null ? null : BridgeApplication.BeginBackendMaintenance(_application);
        await StopHostAsync();
        await _backend.DisposeAsync();
        _tray.Visible = false;
        ExitThread();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        UpdateMenu();
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
        finally
        {
            _busy = false;
            UpdateMenu();
        }
    }

    private void EnsureIdle()
    {
        if (_application is not null && BridgeApplication.IsBusy(_application))
            throw new InvalidOperationException("Wait until active inference finishes before restarting or exiting.");
    }

    private void ConfigureBackend()
    {
        if (_busy || _backend.OwnsRunningBackend)
            return;
        using var executable = new OpenFileDialog { Title = "Select llama-swap.exe", Filter = "llama-swap executable|llama-swap.exe", CheckFileExists = true };
        if (executable.ShowDialog() != DialogResult.OK)
            return;
        using var configuration = new OpenFileDialog { Title = "Select existing llama-swap configuration", Filter = "YAML configuration|*.yaml;*.yml", CheckFileExists = true, InitialDirectory = Path.GetDirectoryName(executable.FileName)! };
        if (configuration.ShowDialog() != DialogResult.OK)
            return;
        try
        {
            using var maintenance = _application is null ? null : BridgeApplication.BeginBackendMaintenance(_application);
            if (_backend.OwnsRunningBackend)
                throw new InvalidOperationException("Stop llama-swap before changing its launch configuration.");
            _backend.Update(new BackendLaunchSettings(executable.FileName, configuration.FileName, _backend.Settings.StartAutomatically));
            UpdateMenu();
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    private void ToggleAutostart()
    {
        try
        {
            WindowsAutostart.Set(!_autostart.Checked);
            _autostart.Checked = WindowsAutostart.Enabled;
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    private void ToggleBackendAutostart()
    {
        try
        {
            using var maintenance = _application is null ? null : BridgeApplication.BeginBackendMaintenance(_application);
            _backend.Update(_backend.Settings with
            {
                StartAutomatically = !_backendAutostart.Checked
            });
            UpdateMenu();
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    private async Task RefreshMenuAsync()
    {
        UpdateMenu();
        var application = _application;
        if (application is null)
            return;
        await UpdateBackendReachabilityAsync(application);
    }

    private async Task UpdateBackendReachabilityAsync(WebApplication application)
    {
        try
        {
            _backendReachable = await BackendLauncher.IsReachableAsync(BridgeApplication.BackendAddress(application));
            _backendStatus.Text = _backendReachable
                ? (_backend.OwnsRunningBackend ? "llama-swap: owned / reachable" : "llama-swap: external / reachable")
                : "llama-swap: not reachable";
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
        UpdateMenu();
    }

    private void UpdateMenu()
    {
        if (_tray is not null && !_tray.Visible)
            return;
        _dashboard.Enabled = _application is not null && !_busy;
        _checkUpdates.Enabled = _application is not null && !_busy;
        _updateItem.Enabled = _application is not null && !_busy;
        _exit.Enabled = !_busy;
        _startBackend.Enabled = _application is not null && _backend.Settings.Executable is not null && !_busy && !_backend.OwnsRunningBackend && !_backendReachable;
        _stopBackend.Enabled = _backend.OwnsRunningBackend && !_busy;
        _restartBackend.Enabled = _application is not null && _backend.OwnsRunningBackend && !_busy;
        _backendAutostart.Enabled = _backend.Settings.Executable is not null && !_busy;
        _backendAutostart.Checked = _backend.Settings.StartAutomatically;
        try
        {
            _autostart.Checked = WindowsAutostart.Enabled;
        }
        catch (Exception) { _autostart.Checked = false; }
    }

    private void OpenDashboard()
    {
        if (_application is not null)
            Open(BridgeApplication.DashboardAddress(_application));
    }

    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            Open(AppPaths.Logs);
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    private void Open(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    private static string Version()
    {
        var information = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(BridgeTrayContext).Assembly)?.InformationalVersion;
        var version = information?.Split('+')[0];
        return string.IsNullOrWhiteSpace(version) ? string.Empty : version;
    }

    private void ReportError(Exception exception)
    {
        BridgeFileLogger.StartupFailure(exception.GetType().Name + ": " + exception.Message);
        _status.Visible = true;
        _tray.Text = "Codex Local Bridge — check logs";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _updatePoll.Dispose();
            _startup.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _style.Dispose();
            _menu.Dispose();
            _headingImage.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}

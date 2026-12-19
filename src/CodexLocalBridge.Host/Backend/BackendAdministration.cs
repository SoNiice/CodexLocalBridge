using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Management.Backend;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Backend;

internal sealed class BackendAdministration(BackendControl? control, BridgeConfiguration configuration, BackendMaintenance maintenance, BackendBackupSettings backupSettings, LlamaHelpCache helpCache)
{
    public BackendControlStatus Status()
    {
        var path = control?.ConfigurationPath();
        return new BackendControlStatus(control is not null, !string.IsNullOrWhiteSpace(path), control?.OwnsRunningBackend() == true, path);
    }

    public BackendConfigSnapshot Read() => ConfigFile().Read();

    public BackendConfigSnapshot Save(string text, string revision)
    {
        using var lease = maintenance.Enter();
        var file = ConfigFile();
        var snapshot = file.Save(text, revision);
        file.Prune(backupSettings.Retention);
        return snapshot;
    }

    public BackendBackupEntry[] Backups() => ConfigFile().Backups();

    public string ReadBackup(string id) => ConfigFile().ReadBackup(id);

    public int Retention() => backupSettings.Retention;

    public int SetRetention(int retention)
    {
        var applied = backupSettings.Set(retention);
        ConfigFile().Prune(applied);
        return applied;
    }

    public string HelpExecutable(string model)
    {
        var file = ConfigFile().Read();
        var entry = BackendYamlEditor.Inspect(file.Text).Models.SingleOrDefault(entry => entry.Key == model) ?? throw new ArgumentException("Select a model in the saved YAML configuration.");
        return LlamaCommandOptions.Executable(entry.Fields?.Command);
    }

    public Task<LlamaHelpResult> ReadHelpAsync(string model, string executable, bool refresh, CancellationToken cancellationToken)
    {
        var current = HelpExecutable(model);
        if (!string.Equals(current, executable, StringComparison.Ordinal))
            throw new InvalidOperationException("The selected executable changed. Review it before continuing.");
        return helpCache.ReadAsync(current, refresh, (path, token) => LlamaHelpReader.ReadAsync(path, token), cancellationToken);
    }

    public Task<BackendRuntimeInfo?> ReadRuntimeAsync(CancellationToken cancellationToken) => BackendRuntimeReader.ReadAsync(configuration.Backend, configuration.BackendApiKey, cancellationToken);

    public async Task<string> RunAsync(string action)
    {
        var controller = control ?? throw new InvalidOperationException("llama-swap lifecycle actions require the Windows tray application.");
        using var lease = maintenance.Enter();
        if ((action is "stop" or "restart") && !controller.OwnsRunningBackend())
            throw new InvalidOperationException("Only llama-swap started by this bridge can be stopped or restarted. Stop the external instance using its original launcher first.");
        if (action is "start" or "restart")
        {
            var config = ConfigFile().Read();
            BackendYamlEditor.Validate(config.Text);
        }

        return action switch
        {
            "start" => await controller.StartAsync(configuration.Backend),
            "stop" => await controller.StopAsync(),
            "restart" => await controller.RestartAsync(configuration.Backend),
            _ => throw new ArgumentException("Unknown llama-swap action.")
        };
    }

    private BackendConfigFile ConfigFile()
    {
        var path = control?.ConfigurationPath();
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Select llama-swap.exe and its configuration using the Windows tray: llama-swap > Configure llama-swap.");
        return new BackendConfigFile(path, Path.Combine(AppPaths.Data, "Backups", "llama-swap"));
    }
}

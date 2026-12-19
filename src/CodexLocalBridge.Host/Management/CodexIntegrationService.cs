using System.Text;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Management.Integration;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Management;

internal sealed class CodexIntegrationService(BridgeConfiguration configuration, CatalogStore catalogs, BridgeStatistics statistics, RuntimeSettingsStore settings, ModelDiscovery discovery) : IDisposable
{
    private readonly CodexStateFiles _files = new(AppPaths.CodexHome);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IntegrationStatus> StatusAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = catalogs.Current;
            var config = Text(_files.Read().Config);
            var installed = false;
            var inconsistent = false;
            try
            {
                installed = current.SharedPrefix is not null && CodexManagedConfig.IsInstalled(config, _files.CatalogPath, BaseUrl(current));
                inconsistent = CodexManagedConfig.HasMarkers(config) && !installed;
            }
            catch (InvalidOperationException)
            {
                inconsistent = true;
            }
            return new IntegrationStatus(installed, inconsistent, current.SharedPrefix is not null, CodexNativeClient.IsRunning(), CodexNativeClient.FindExecutable() is not null, _files.LatestBackup is not null, current.Registrations);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveModelAsync(ModelRegistration registration, CancellationToken cancellationToken)
    {
        registration.Validate();
        await MutateAsync(async before =>
        {
            if (registration.Enabled && !(await discovery.ReadAsync(cancellationToken)).Any(model => model.Id == registration.Id))
                throw new InvalidOperationException("Enabled model must be present in llama-swap's current model listing.");
            var editor = before.State is null ? CatalogEditor.Prepare(_files.ReadCloudCache()) : CatalogEditor.Load(before);
            editor.Upsert(registration);
            return editor.Build(before.Config);
        }, cancellationToken);
    }

    public Task RemoveModelAsync(string id, CancellationToken cancellationToken) => MutateAsync(before =>
    {
        var editor = CatalogEditor.Load(before);
        editor.Remove(id);
        return Task.FromResult(editor.Build(before.Config));
    }, cancellationToken);

    public Task SealAsync(CancellationToken cancellationToken) => MutateAsync(before => Task.FromResult(CatalogEditor.Load(before).Seal(before)), cancellationToken);

    public Task InstallAsync(CancellationToken cancellationToken) => MutateAsync(async before =>
    {
        var catalog = BridgeCatalog.LoadBytes(before.State, before.Catalog, configuration.RequireCatalogChecksum);
        if (catalog.SharedPrefix is null)
            throw new InvalidOperationException("Register a llama-swap model before installing Codex integration.");
        var candidate = CodexManagedConfig.Install(Text(before.Config), _files.CatalogPath, BaseUrl(catalog));
        await CodexNativeClient.ValidateConfigAsync(candidate, cancellationToken);
        return before with
        {
            Config = Encoding.UTF8.GetBytes(candidate)
        };
    }, cancellationToken);

    public Task UndoAsync(CancellationToken cancellationToken) => MutateAsync(before =>
    {
        var original = Text(before.Config);
        var next = CodexManagedConfig.Remove(original);
        return Task.FromResult(next == original ? before : before with
        {
            Config = Encoding.UTF8.GetBytes(next)
        });
    }, cancellationToken);

    public Task RestoreAsync(CancellationToken cancellationToken) => MutateAsync(before =>
    {
        var name = _files.LatestBackup ?? throw new InvalidOperationException("No native management backup exists yet.");
        var backup = _files.ReadBackup(name);
        var previous = BridgeCatalog.LoadBytes(backup.State, backup.Catalog, false);
        var current = BridgeCatalog.LoadBytes(before.State, before.Catalog, false);
        if (previous.SharedPrefix != current.SharedPrefix && CodexManagedConfig.HasMarkers(Text(before.Config)))
            throw new InvalidOperationException("Remove Codex integration before restoring a different provider route.");
        return Task.FromResult(before with
        {
            State = backup.State,
            Catalog = backup.Catalog
        });
    }, cancellationToken);

    public async Task<int> SmokeTestAsync(string model, bool allowCloud, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var catalog = catalogs.Current;
            if (!catalog.IsLocal(model) && (!allowCloud || !catalog.IsCloud(model)))
                throw new InvalidOperationException("Choose a registered local model or explicitly authorize cloud usage.");
            EnsureIdle();
            return await CodexNativeClient.SmokeTestAsync(model, _files.CatalogPath, BaseUrl(catalog), AppPaths.CodexHome, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task MutateAsync(Func<CodexFilesSnapshot, Task<CodexFilesSnapshot>> transform, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureIdle();
            if (CodexNativeClient.IsRunning())
                throw new InvalidOperationException("Close Codex Desktop and all Codex CLI sessions before changing the catalog or integration.");
            using var fileLock = _files.Acquire();
            _files.Recover();
            var before = _files.Read();
            var existing = BridgeCatalog.LoadBytes(before.State, before.Catalog, configuration.RequireCatalogChecksum);
            if (existing.SharedPrefix != catalogs.Current.SharedPrefix || !(existing.CatalogBytes ?? []).AsSpan().SequenceEqual(catalogs.Current.CatalogBytes ?? []) || !(existing.StateBytes ?? []).AsSpan().SequenceEqual(catalogs.Current.StateBytes ?? []))
                throw new InvalidOperationException("Catalog changed outside this bridge instance. Restart before making changes.");
            var next = await transform(before);
            var validated = BridgeCatalog.LoadBytes(next.State, next.Catalog, configuration.RequireCatalogChecksum);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureIdle();
            if (CodexNativeClient.IsRunning())
                throw new InvalidOperationException("Codex started during the operation. No files were changed.");
            _files.Commit(before, next);
            catalogs.Publish(validated);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureIdle()
    {
        var runtime = settings.Current;
        var snapshot = statistics.Snapshot(runtime.NamespaceMode, runtime.ToolProfile);
        if (snapshot.Local.Active != 0 || snapshot.Cloud.Active != 0)
            throw new InvalidOperationException("Wait until all active inference requests have finished.");
    }

    private string BaseUrl(BridgeCatalog catalog) => configuration.Origin + (catalog.SharedPrefix ?? throw new InvalidOperationException("No prepared provider route."));
    private static string Text(byte[]? value) => value is null ? "" : Encoding.UTF8.GetString(value).TrimStart('\uFEFF');
    public void Dispose() => _gate.Dispose();
}

using System.Text;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Management.Backend;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class BackendConfigurationTests
{
    private const string Configuration = """
        # Original settings
        healthCheckTimeout: 300
        logLevel: info
        startPort: 47101
        macros:
          shared: --threads 8
        models:
          "qwen:test":
            name: Qwen test
            proxy: http://127.0.0.1:${PORT}
            ttl: 1800
            custom:
              enabled: true
            cmd: >-
              "C:/AI/llama server.exe" --host 127.0.0.1 --port ${PORT}
              --model "C:/models/test --parallel 8.gguf" --ctx-size 262144
              --parallel 1 --threads 8 --jinja
        """;

    [Fact]
    public void GuidedEditingChangesOnlySelectedValuesAndPreservesUnknownSections()
    {
        var view = BackendYamlEditor.Inspect(Configuration);
        Assert.True(view.StructuredEditingAvailable);
        var original = Assert.Single(view.Models);
        Assert.Equal("qwen:test", original.Key);
        Assert.Equal(1, original.Parallel);
        Assert.Equal(262144, original.ContextSize);
        Assert.Equal("Qwen test", original.Fields?.Name);
        var edited = BackendYamlEditor.Apply(Configuration, new BackendYamlEdit("model", "upsert", original.Key, original.Yaml, true, 2, 524288, new BackendModelFields(Name: "Edited model", Ttl: 3600)));
        var after = BackendYamlEditor.Inspect(edited);
        var model = Assert.Single(after.Models);
        Assert.Equal(2, model.Parallel);
        Assert.Equal(524288, model.ContextSize);
        Assert.Equal("Edited model", model.Fields?.Name);
        Assert.Equal(3600, model.Fields?.Ttl);
        Assert.Contains("test --parallel 8.gguf", model.Fields!.Command);
        Assert.Contains("--threads 8", model.Fields!.Command);
        Assert.Contains("custom:", model.Yaml);
        Assert.Equal(view.Sections, after.Sections);

        var duplicate = BackendYamlEditor.Apply(edited, new BackendYamlEdit("model", "upsert", "qwen:copy", model.Yaml, false, 1, null));
        var copyView = BackendYamlEditor.Inspect(duplicate);
        Assert.Equal(2, copyView.Models.Length);
        Assert.Equal(1, copyView.Models.Single(entry => entry.Key == "qwen:copy").Parallel);
        Assert.Equal(2, copyView.Models.Single(entry => entry.Key == "qwen:test").Parallel);
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Apply(duplicate, new BackendYamlEdit("model", "upsert", "qwen:test", model.Yaml, false, null, null)));
        var removed = BackendYamlEditor.Apply(duplicate, new BackendYamlEdit("model", "remove", "qwen:copy", null, false, null, null));
        Assert.Single(BackendYamlEditor.Inspect(removed).Models);
        var global = BackendYamlEditor.Apply(removed, new BackendYamlEdit("section", "upsert", "logLevel", "debug", true, null, null));
        Assert.Contains("debug", BackendYamlEditor.Inspect(global).Sections.Single(entry => entry.Key == "logLevel").Yaml);
    }

    [Fact]
    public void CommandHelperRejectsMacrosMissingOptionsAndAmbiguousValues()
    {
        Assert.Equal("server -np=2 -c 262144", LlamaCommandOptions.Replace("server -np=1 -c 262144", 2, "--parallel", "-np"));
        Assert.Throws<ArgumentException>(() => LlamaCommandOptions.Replace("server --parallel ${slots}", 2, "--parallel", "-np"));
        Assert.Throws<ArgumentException>(() => LlamaCommandOptions.Replace("server --parallel 1 -np 2", 3, "--parallel", "-np"));
        Assert.Throws<ArgumentException>(() => LlamaCommandOptions.Replace("server --model \"test --parallel 8.gguf\"", 2, "--parallel", "-np"));
        Assert.Throws<ArgumentException>(() => LlamaCommandOptions.Replace("server --parallel \"1\"", 2, "--parallel", "-np"));
    }

    [Fact]
    public void ComplexYamlStaysRawAndInvalidYamlIsRejected()
    {
        const string anchored = """
            macros: &shared
              threads: 8
            models:
              test:
                macros: *shared
                cmd: llama-server --parallel 1
            """;
        BackendYamlEditor.Validate(anchored);
        Assert.False(BackendYamlEditor.Inspect(anchored).StructuredEditingAvailable);
        Assert.Throws<InvalidOperationException>(() => BackendYamlEditor.Apply(anchored, new BackendYamlEdit("section", "upsert", "logLevel", "info", false, null, null)));
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Validate("models: ["));
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Validate("models: []"));
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Validate("models: {}\n---\nmodels: {}"));
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Validate("models: {}\nmodels: {}"));
    }

    [Fact]
    public void FileSaveBacksUpExactBytesAndRejectsStaleDrafts()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bridge-yaml-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "config.yaml");
            var backups = Path.Combine(folder, "backups");
            var original = Encoding.UTF8.GetBytes(Configuration);
            File.WriteAllBytes(path, original);
            var file = new BackendConfigFile(path, backups);
            var snapshot = file.Read();
            var changed = Configuration.Replace("logLevel: info", "logLevel: debug", StringComparison.Ordinal);
            var saved = file.Save(changed, snapshot.Revision);
            Assert.NotEqual(snapshot.Revision, saved.Revision);
            Assert.NotNull(saved.BackupPath);
            Assert.Equal(original, File.ReadAllBytes(saved.BackupPath));
            Assert.Equal(changed, File.ReadAllText(path));
            Assert.Contains("# Original settings", File.ReadAllText(path));
            Assert.Throws<InvalidOperationException>(() => file.Save(Configuration, snapshot.Revision));
            Assert.Throws<ArgumentException>(() => file.Save("models: [", saved.Revision));
            Assert.Equal(changed, File.ReadAllText(path));
            var same = file.Save(changed, saved.Revision);
            Assert.Null(same.BackupPath);
            Assert.Single(Directory.GetFiles(backups));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void MaintenanceExcludesNewAndExistingBridgeRequests()
    {
        var gate = new BackendMaintenance();
        var first = gate.TryEnterRequest();
        var second = gate.TryEnterRequest();
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Throws<InvalidOperationException>(() => gate.Enter());
        first.Dispose();
        first.Dispose();
        Assert.Throws<InvalidOperationException>(() => gate.Enter());
        second.Dispose();
        using (gate.Enter())
        {
            Assert.Null(gate.TryEnterRequest());
            Assert.Throws<InvalidOperationException>(() => gate.Enter());
        }
        using var next = gate.TryEnterRequest();
        Assert.NotNull(next);
    }

    [Fact]
    public async Task LifecycleRefusesExternalAndRunsOwnedRestartUnderMaintenance()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bridge-restart-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "config.yaml");
            File.WriteAllText(path, Configuration);
            var gate = new BackendMaintenance();
            var owned = false;
            var calls = 0;
            var control = new BackendControl(() => path, () => owned, _ => Task.FromResult("started"), () => Task.FromResult("stopped"), _ =>
            {
                Assert.Null(gate.TryEnterRequest());
                calls++;
                return Task.FromResult("restarted");
            });
            var runtime = new RuntimeSettings("All", "Coding", 1800, 600, false);
            var config = new BridgeConfiguration(47110, new Uri("http://127.0.0.1:47100/v1/"), false, runtime);
            var backend = new BackendAdministration(control, config, gate, new BackendBackupSettings(Path.Combine(folder, "backups.json")), new LlamaHelpCache());
            await Assert.ThrowsAsync<InvalidOperationException>(() => backend.RunAsync("restart"));
            Assert.Equal(0, calls);
            owned = true;
            using (gate.TryEnterRequest())
                await Assert.ThrowsAsync<InvalidOperationException>(() => backend.RunAsync("restart"));
            Assert.Equal("restarted", await backend.RunAsync("restart"));
            Assert.Equal(1, calls);
            File.WriteAllText(path, "models: [");
            await Assert.ThrowsAsync<ArgumentException>(() => backend.RunAsync("restart"));
            Assert.Equal(1, calls);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

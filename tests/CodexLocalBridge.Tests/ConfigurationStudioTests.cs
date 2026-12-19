using System.Diagnostics;
using System.Text;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Management.Backend;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class ConfigurationStudioTests
{
    private const string Configuration = """
        # Bridge settings
        logLevel: info

        macros:
          shared: --threads 8
        models:
          "qwen:test":
            name: Qwen test
            proxy: http://127.0.0.1:${PORT}
            ttl: 1800
            custom-flag: 42
            cmd: >-
              "C:/AI/llama server.exe" --host 127.0.0.1 --port ${PORT}
              --model "C:/models/test.gguf" --ctx-size 262144
              --parallel 1 --new-fancy-flag 7 --threads 8 --jinja
          "llama:small":
            name: Llama small
            cmd: llama-server --model small.gguf --ctx-size 8192 --parallel 2
        """;

    [Fact]
    public void UnchangedConfigurationRemainsByteIdentical()
    {
        var view = BackendYamlEditor.Inspect(Configuration);
        Assert.True(view.StructuredEditingAvailable);
        foreach (var model in view.Models)
        {
            var unchanged = BackendYamlEditor.Apply(Configuration, new BackendYamlEdit("model", "upsert", model.Key, model.Yaml, true, null, null));
            Assert.Equal(Configuration, unchanged);
        }
        foreach (var section in view.Sections)
        {
            var unchanged = BackendYamlEditor.Apply(Configuration, new BackendYamlEdit("section", "upsert", section.Key, section.Yaml, true, null, null));
            Assert.Equal(Configuration, unchanged);
        }
    }

    [Fact]
    public void ScalarEditChangesOnlyItsOwnLineAndPreservesTheRest()
    {
        var edited = BackendYamlEditor.Apply(Configuration, new BackendYamlEdit("section", "upsert", "logLevel", "debug", true, null, null));
        AssertOnlyLineChanged(Configuration, edited, "logLevel: info", "logLevel: debug");
        Assert.Contains("# Bridge settings", edited, StringComparison.Ordinal);
        Assert.Contains("custom-flag: 42", edited, StringComparison.Ordinal);
        Assert.Contains("--new-fancy-flag 7", edited, StringComparison.Ordinal);
    }

    [Fact]
    public void MultilineCommandArgumentEditChangesOnlyTheValueToken()
    {
        var view = BackendYamlEditor.Inspect(Configuration);
        var model = view.Models.Single(entry => entry.Key == "qwen:test");
        var edited = BackendYamlEditor.Apply(Configuration, new BackendYamlEdit("model", "upsert", model.Key, model.Yaml, true, null, null, Arguments: [new LlamaArgumentEdit("--ctx-size", "replace", "131072")]));
        AssertOnlyLineChanged(Configuration, edited, "--ctx-size 262144", "--ctx-size 131072");
        var after = BackendYamlEditor.Inspect(edited);
        Assert.Equal(131072, after.Models.Single(entry => entry.Key == "qwen:test").ContextSize);
        Assert.Contains("--parallel 1", edited, StringComparison.Ordinal);
        Assert.Contains("--new-fancy-flag 7", edited, StringComparison.Ordinal);
    }

    [Fact]
    public void LineEndingsAndTrailingNewlinesArePreserved()
    {
        var normalized = Configuration.Replace("\r\n", "\n", StringComparison.Ordinal);
        var crlf = string.Join("\r\n", normalized.Split('\n')) + "\r\n";
        var edited = BackendYamlEditor.Apply(crlf, new BackendYamlEdit("section", "upsert", "logLevel", "debug", true, null, null));
        Assert.DoesNotContain("\n", edited.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("logLevel: debug\r\n", edited, StringComparison.Ordinal);
        Assert.EndsWith("\r\n", edited, StringComparison.Ordinal);

        var lf = normalized + "\n";
        var plain = BackendYamlEditor.Apply(lf, new BackendYamlEdit("section", "upsert", "logLevel", "debug", true, null, null));
        Assert.DoesNotContain("\r", plain, StringComparison.Ordinal);
        Assert.Contains("logLevel: debug\n", plain, StringComparison.Ordinal);
        Assert.EndsWith("\n", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void FileSavePreservesBomCommentsAndBackupsExactBytes()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bridge-studio-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "config.yaml");
            var backups = Path.Combine(folder, "backups");
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Configuration + "\n")).ToArray();
            File.WriteAllBytes(path, bytes);
            var file = new BackendConfigFile(path, backups);
            var snapshot = file.Read();
            Assert.DoesNotContain("\uFEFF", snapshot.Text, StringComparison.Ordinal);
            var changed = snapshot.Text.Replace("logLevel: info", "logLevel: debug", StringComparison.Ordinal);
            var saved = file.Save(changed, snapshot.Revision);
            var result = File.ReadAllBytes(path);
            Assert.True(result.AsSpan().StartsWith(Encoding.UTF8.Preamble));
            Assert.EndsWith("\n", Encoding.UTF8.GetString(result[Encoding.UTF8.GetPreamble().Length..]), StringComparison.Ordinal);
            Assert.Equal(bytes, File.ReadAllBytes(saved.BackupPath!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ModelsCanBeAddedDuplicatedRenamedAndRemoved()
    {
        var added = BackendYamlEditor.Apply(Configuration, new BackendYamlEdit("model", "upsert", "extra", "name: Extra\ncmd: llama-server --model extra.gguf\n", false, null, null));
        var addedView = BackendYamlEditor.Inspect(added);
        Assert.Equal(3, addedView.Models.Length);

        var duplicated = BackendYamlEditor.Apply(added, new BackendYamlEdit("model", "upsert", "extra-copy", addedView.Models.Single(entry => entry.Key == "extra").Yaml, false, null, null));
        Assert.Equal(4, BackendYamlEditor.Inspect(duplicated).Models.Length);

        var renamed = BackendYamlEditor.Apply(duplicated, new BackendYamlEdit("model", "rename", "extra-final", null, false, null, null, FromKey: "extra"));
        var renamedView = BackendYamlEditor.Inspect(renamed);
        Assert.Contains("extra-final", renamedView.Models.Select(entry => entry.Key));
        Assert.DoesNotContain("extra", renamedView.Models.Select(entry => entry.Key));
        Assert.Contains("name: Extra", renamedView.Models.Single(entry => entry.Key == "extra-final").Yaml, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Apply(renamed, new BackendYamlEdit("model", "rename", "extra-copy", null, false, null, null, FromKey: "extra-final")));
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Apply(renamed, new BackendYamlEdit("model", "rename", "other", null, false, null, null, FromKey: "missing")));
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Apply(renamed, new BackendYamlEdit("section", "rename", "other", null, false, null, null, FromKey: "logLevel")));

        var removed = BackendYamlEditor.Apply(renamed, new BackendYamlEdit("model", "remove", "extra-copy", null, false, null, null));
        var removedView = BackendYamlEditor.Inspect(removed);
        Assert.Equal(3, removedView.Models.Length);
        Assert.DoesNotContain("extra-copy", removedView.Models.Select(entry => entry.Key));
    }

    [Fact]
    public void DuplicateKeysAreRejectedWithTheirLocation()
    {
        var error = Assert.Throws<ArgumentException>(() => BackendYamlEditor.Validate("logLevel: info\nlogLevel: debug\n"));
        Assert.Contains("line 2", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => BackendYamlEditor.Validate("models:\n  test:\n    name: a\n    name: b\n    cmd: llama-server\n"));
        BackendYamlEditor.Validate(Configuration);
    }

    [Fact]
    public void PresetStorePersistsAndValidatesAcrossRestart()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bridge-preset-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "presets.json");
            var store = new BackendPresetStore(path);
            Assert.Empty(store.List());
            store.Save(new LlamaPreset("Balanced", [new LlamaPresetOption("--parallel", "value", "4")]));
            var reloaded = new BackendPresetStore(path).List();
            Assert.Single(reloaded);
            Assert.Equal("Balanced", reloaded[0].Name);
            store.Save(new LlamaPreset("Balanced", [new LlamaPresetOption("--parallel", "value", "8"), new LlamaPresetOption("--jinja", "switch", null)]));
            var updated = new BackendPresetStore(path).List();
            Assert.Equal("8", updated[0].Options[0].Value);
            Assert.Equal("switch", updated[0].Options[1].Kind);
            Assert.Throws<ArgumentException>(() => store.Save(new LlamaPreset(string.Empty, [new LlamaPresetOption("--parallel", "value", "4")])));
            Assert.Throws<ArgumentException>(() => store.Save(new LlamaPreset("Bad", [new LlamaPresetOption("--model", "value", "test.gguf")])));
            Assert.Throws<ArgumentException>(() => store.Save(new LlamaPreset("Dup", [new LlamaPresetOption("--parallel", "value", "1"), new LlamaPresetOption("--parallel", "value", "2")])));
            store.Remove("Balanced");
            Assert.Empty(new BackendPresetStore(path).List());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void BackupsCanBeReadRestoredAndPruned()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bridge-backup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "config.yaml");
            var backups = Path.Combine(folder, "backups");
            File.WriteAllText(path, Configuration);
            var file = new BackendConfigFile(path, backups);
            var snapshot = file.Read();
            var saved = file.Save(Configuration.Replace("logLevel: info", "logLevel: debug", StringComparison.Ordinal), snapshot.Revision);
            var backupId = Path.GetFileName(saved.BackupPath!);
            Assert.Equal(Configuration, file.ReadBackup(backupId));
            Assert.Throws<ArgumentException>(() => file.ReadBackup("../outside.bak"));

            var restored = file.Save(file.ReadBackup(backupId), saved.Revision);
            Assert.Equal(Configuration, File.ReadAllText(path));
            Assert.NotNull(restored.BackupPath);

            var text = Configuration;
            var revision = restored.Revision;
            for (var index = 0; index < 4; index++)
            {
                text = index % 2 == 0
                    ? text.Replace("logLevel: info", "logLevel: debug", StringComparison.Ordinal)
                    : text.Replace("logLevel: debug", "logLevel: info", StringComparison.Ordinal);
                var result = file.Save(text, revision);
                revision = result.Revision;
            }
            Assert.Equal(6, file.Backups().Length);
            Assert.Equal(4, file.Prune(2));
            Assert.Equal(2, file.Backups().Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void BackupRetentionSettingsPersistAndValidate()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bridge-retention-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "retention.json");
            Assert.Equal(BackendBackupSettings.DefaultRetention, new BackendBackupSettings(path).Retention);
            var store = new BackendBackupSettings(path);
            store.Set(5);
            Assert.Equal(5, new BackendBackupSettings(path).Retention);
            Assert.Throws<ArgumentException>(() => store.Set(0));
            Assert.Throws<ArgumentException>(() => store.Set(201));
            File.WriteAllText(path, "not json");
            Assert.Equal(BackendBackupSettings.DefaultRetention, new BackendBackupSettings(path).Retention);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void HelpParserExtractsFlagsAliasesPlaceholdersAndDefaults()
    {
        const string help = """
            options:

              -h, --help                  show help message and exit
              -c, --ctx-size N             set the size of the prompt context (default: 4096)
                  --verbose-prompt         print a verbose prompt before generation (default: false)
              -np, --parallel N           number of parallel sequences to decode (default: -1)
              --temp F                    sample temperature (default: 0.80)
              --model F32.gguf            model path override
            some unindented section
              not an option line
            """;
        var options = LlamaHelpParser.Parse(help);
        var ctx = Assert.Single(options, option => option.Name == "--ctx-size");
        Assert.Equal(["-c"], ctx.Aliases);
        Assert.Equal("N", ctx.Placeholder);
        Assert.Equal("4096", ctx.Default);
        Assert.Contains("prompt context", ctx.Description, StringComparison.Ordinal);
        var parallel = Assert.Single(options, option => option.Name == "--parallel");
        Assert.Equal(["-np"], parallel.Aliases);
        Assert.Equal("-1", parallel.Default);
        var verbose = Assert.Single(options, option => option.Name == "--verbose-prompt");
        Assert.Null(verbose.Placeholder);
        Assert.Equal("false", verbose.Default);
        var temp = Assert.Single(options, option => option.Name == "--temp");
        Assert.Equal("F", temp.Placeholder);
        Assert.Equal("0.80", temp.Default);
        var model = Assert.Single(options, option => option.Name == "--model");
        Assert.Null(model.Placeholder);
        Assert.Contains("model path override", model.Description, StringComparison.Ordinal);
        Assert.DoesNotContain(options, option => option.Name == "not");
    }

    [Fact]
    public void HelpParserToleratesMalformedAndEmptyInput()
    {
        Assert.Empty(LlamaHelpParser.Parse(null));
        Assert.Empty(LlamaHelpParser.Parse(string.Empty));
        Assert.Empty(LlamaHelpParser.Parse("no options here\njust text\n"));
        Assert.Empty(LlamaHelpParser.Parse("  -  \n  ,--\n  -- \n"));
        var partial = LlamaHelpParser.Parse("--ctx-size N description without indentation context\n");
        Assert.Empty(partial);
    }

    [Fact]
    public async Task HelpReaderHandlesSuccessFailureTimeoutAndCache()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => LlamaHelpReader.ReadAsync(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".exe"), TestContext.Current.CancellationToken));

        var text = await LlamaHelpReader.RunAsync(new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, ArgumentList = { "--help" } }, TestContext.Current.CancellationToken);
        Assert.NotEmpty(text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LlamaHelpReader.RunAsync(new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, ArgumentList = { "--not-a-real-flag-xyz" } }, TestContext.Current.CancellationToken));

        if (OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "waitfor.exe")))
        {
            var waiting = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "waitfor.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            waiting.ArgumentList.Add("BridgeStudioTimeoutTest");
            waiting.ArgumentList.Add("/t");
            waiting.ArgumentList.Add("30");
            var timeout = await Assert.ThrowsAsync<InvalidOperationException>(() => LlamaHelpReader.RunAsync(waiting, TestContext.Current.CancellationToken, 1));
            Assert.Contains("timed out", timeout.Message, StringComparison.Ordinal);
        }

        var executable = Environment.ProcessPath!;
        var cache = new LlamaHelpCache();
        var reads = 0;
        var first = await cache.ReadAsync(executable, false, (_, _) => { reads++; return Task.FromResult("options:\n  --sample flag description"); }, TestContext.Current.CancellationToken);
        Assert.False(first.Cached);
        Assert.Single(first.Options, option => option.Name == "--sample");
        var second = await cache.ReadAsync(executable, false, (_, _) => { reads++; return Task.FromResult(string.Empty); }, TestContext.Current.CancellationToken);
        Assert.True(second.Cached);
        Assert.Equal(1, reads);
        var refreshed = await cache.ReadAsync(executable, true, (_, _) => { reads++; return Task.FromResult("options:\n  --other flag"); }, TestContext.Current.CancellationToken);
        Assert.False(refreshed.Cached);
        Assert.Equal(2, reads);
    }

    private static void AssertOnlyLineChanged(string before, string after, string expectedOld, string expectedNew)
    {
        var oldLines = before.Split('\n');
        var newLines = after.Split('\n');
        Assert.Equal(oldLines.Length, newLines.Length);
        var changed = oldLines.Zip(newLines).Where(pair => pair.First != pair.Second).ToArray();
        Assert.Single(changed);
        Assert.Contains(expectedOld, changed[0].First, StringComparison.Ordinal);
        Assert.Contains(expectedNew, changed[0].Second, StringComparison.Ordinal);
    }
}

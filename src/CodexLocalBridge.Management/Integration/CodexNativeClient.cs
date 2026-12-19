using System.Diagnostics;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Management.Integration;

internal static class CodexNativeClient
{
    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("codex");
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    public static string? FindExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "codex.exe" : "codex";
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => directory.Trim('"')).Where(Path.IsPathFullyQualified).Select(directory => Path.Combine(directory, name));
        if (OperatingSystem.IsWindows())
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
            if (Directory.Exists(root))
                candidates = candidates.Concat(Directory.EnumerateDirectories(root).OrderByDescending(Directory.GetLastWriteTimeUtc).Select(directory => Path.Combine(directory, name)));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task ValidateConfigAsync(string candidate, CancellationToken cancellationToken)
    {
        var executable = FindExecutable() ?? throw new InvalidOperationException("Native Codex CLI executable was not found. Install Codex or add its executable directory to PATH.");
        var directory = Directory.CreateTempSubdirectory("codex-bridge-validate-");
        try
        {
            AtomicFile.WriteText(Path.Combine(directory.FullName, "config.toml"), candidate);
            var code = await RunAsync(executable, ["app-server", "--print-startup-config"], directory.FullName, directory.FullName, TimeSpan.FromSeconds(30), cancellationToken);
            if (code != 0)
                throw new InvalidOperationException("Codex rejected the candidate configuration. Original files are unchanged.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    public static async Task<int> SmokeTestAsync(string model, string catalogPath, string baseUrl, string codexHome, CancellationToken cancellationToken)
    {
        var executable = FindExecutable() ?? throw new InvalidOperationException("Native Codex CLI executable was not found.");
        var directory = Directory.CreateTempSubdirectory("codex-bridge-test-");
        try
        {
            string[] arguments = ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "-m", model,
                "-c", "model_catalog_json=" + CodexManagedConfig.Quote(catalogPath), "-c", "model_provider=\"codex_local_bridge\"",
                "-c", "model_providers.codex_local_bridge.name=\"Codex Local Bridge\"", "-c", "model_providers.codex_local_bridge.base_url=" + CodexManagedConfig.Quote(baseUrl),
                "-c", "model_providers.codex_local_bridge.wire_api=\"responses\"", "-c", "model_providers.codex_local_bridge.requires_openai_auth=true",
                "-c", "model_providers.codex_local_bridge.supports_websockets=false", "-c", "model_providers.codex_local_bridge.stream_idle_timeout_ms=1800000",
                "-c", "model_providers.codex_local_bridge.capabilities.remote_compaction=\"unsupported\"", "Say hello in one sentence. Do not use tools."];
            return await RunAsync(executable, arguments, directory.FullName, codexHome, TimeSpan.FromSeconds(110), cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<int> RunAsync(string executable, string[] arguments, string workingDirectory, string home, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            }
        };
        process.StartInfo.Environment["CODEX_HOME"] = home;
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        if (!process.Start())
            throw new InvalidOperationException("Could not start the native Codex process.");
        process.StandardInput.Close();
        try
        {
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, deadline.Token), process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token), process.WaitForExitAsync(deadline.Token));
            return process.ExitCode;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}

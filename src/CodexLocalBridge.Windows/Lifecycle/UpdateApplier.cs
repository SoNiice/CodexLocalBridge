using System.ComponentModel;
using System.Diagnostics;
using CodexLocalBridge.Host.Persistence;

namespace CodexLocalBridge.Windows.Lifecycle;

internal static class UpdateApplier
{
    private static readonly TimeSpan ParentExitTimeout = TimeSpan.FromSeconds(120);

    public static void Run(string stagingDirectory, int parentProcessId)
    {
        try
        {
            WaitForParentExit(parentProcessId);
            ReplaceInstallDirectory(stagingDirectory);
            LaunchInstalledApp();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            BridgeFileLogger.StartupFailure("Update apply failed (" + exception.GetType().Name + "). " + exception.Message);
        }
        finally
        {
            Environment.Exit(0);
        }
    }

    private static void WaitForParentExit(int parentProcessId)
    {
        using var deadline = new CancellationTokenSource(ParentExitTimeout);
        while (true)
        {
            try
            {
                using var parent = Process.GetProcessById(parentProcessId);
                if (parent.HasExited)
                    return;
            }
            catch (ArgumentException)
            {
                return;
            }
            if (deadline.IsCancellationRequested)
            {
                TryKillProcessTree(parentProcessId);
                return;
            }
            Thread.Sleep(250);
        }
    }

    private static void TryKillProcessTree(int parentProcessId)
    {
        try
        {
            using var parent = Process.GetProcessById(parentProcessId);
            parent.Kill(entireProcessTree: true);
            parent.WaitForExit(5000);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
        }
    }

    private static void ReplaceInstallDirectory(string stagingDirectory)
    {
        var baseDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var currentExecutable = Environment.ProcessPath ?? Path.Combine(baseDirectory, "CodexLocalBridge.exe");
        var backupExecutable = currentExecutable + ".old";
        if (File.Exists(backupExecutable))
            File.Delete(backupExecutable);
        if (File.Exists(currentExecutable))
            File.Move(currentExecutable, backupExecutable);
        try
        {
            foreach (var file in Directory.EnumerateFiles(stagingDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(stagingDirectory, file);
                var destination = Path.GetFullPath(Path.Combine(baseDirectory, relative));
                if (!destination.StartsWith(baseDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }
            Directory.Delete(stagingDirectory, recursive: true);
        }
        catch
        {
            if (File.Exists(backupExecutable) && !File.Exists(currentExecutable))
                File.Move(backupExecutable, currentExecutable);
            throw;
        }
        if (File.Exists(backupExecutable))
            File.Delete(backupExecutable);
    }

    private static void LaunchInstalledApp()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexLocalBridge.exe");
        if (!File.Exists(executable))
            return;
        Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = AppContext.BaseDirectory
        });
    }
}

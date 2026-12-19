using System.Diagnostics;

namespace CodexLocalBridge.Management.Backend;

internal static class LlamaHelpReader
{
    private const int MaximumCharacters = 256 * 1024;

    public static Task<string> ReadAsync(string executable, CancellationToken cancellationToken, int timeoutSeconds = 15)
    {
        var start = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--help");
        return RunAsync(start, cancellationToken, timeoutSeconds);
    }

    public static async Task<string> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken, int timeoutSeconds = 15)
    {
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start llama-server --help.");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException)
        {
            throw new ArgumentException("The selected llama-server executable could not be started.", exception);
        }
        using var owned = process;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 120)));
        try
        {
            var output = ReadBoundedAsync(process.StandardOutput, deadline.Token);
            var error = ReadBoundedAsync(process.StandardError, deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            var text = await output;
            var diagnostics = await error;
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"llama-server --help exited with code {process.ExitCode}.");
            return string.Join('\n', new[] { text, diagnostics }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("llama-server --help timed out.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
            }
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var output = new System.Text.StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (count == 0)
                break;
            var available = Math.Min(count, Math.Max(0, MaximumCharacters - output.Length));
            output.Append(buffer, 0, available);
            truncated |= available < count;
        }
        if (truncated)
            output.AppendLine().Append("[Help output truncated]");
        return output.ToString();
    }
}

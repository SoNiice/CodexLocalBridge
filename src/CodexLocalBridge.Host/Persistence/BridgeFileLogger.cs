using System.Text.RegularExpressions;
using System.Threading.Channels;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Persistence;

internal sealed partial class BridgeFileLogger : ILoggerProvider
{
    private const int FileLimit = 2 * 1024 * 1024;
    private const int Retention = 7;
    private readonly Channel<string> _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly Task _writer;
    private readonly string _directory;

    public BridgeFileLogger(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        _writer = Task.Run(WriteAsync);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public static void StartupFailure(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            var path = Path.Combine(AppPaths.Logs, "startup.log");
            if (File.Exists(path) && new FileInfo(path).Length >= FileLimit)
                File.Move(path, path + ".previous", true);
            File.AppendAllText(path, DateTimeOffset.UtcNow.ToString("O") + " " + Sanitize(message) + Environment.NewLine);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine("Could not write bridge startup log: " + exception.GetType().Name);
        }
    }

    public static string ReadRecent()
    {
        if (!Directory.Exists(AppPaths.Logs))
            return "No logs recorded.";
        var latest = Directory.EnumerateFiles(AppPaths.Logs, "bridge-*.log").OrderDescending(StringComparer.Ordinal).FirstOrDefault();
        if (latest is null)
            return "No session logs recorded.";
        using var stream = new FileStream(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var offset = Math.Max(0, stream.Length - 128 * 1024);
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        if (offset > 0)
            _ = reader.ReadLine();
        return SanitizeRoutes(reader.ReadToEnd());
    }

    public void Dispose()
    {
        _lines.Writer.TryComplete();
        try
        {
            _writer.GetAwaiter().GetResult();
        }
        catch (IOException)
        {
        }
    }

    private async Task WriteAsync()
    {
        StreamWriter? writer = null;
        try
        {
            await foreach (var line in _lines.Reader.ReadAllAsync())
            {
                if (writer is null || writer.BaseStream.Length >= FileLimit)
                {
                    if (writer is not null)
                        await writer.DisposeAsync();
                    var path = Path.Combine(_directory, "bridge-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8] + ".log");
                    writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
                    foreach (var expired in Directory.EnumerateFiles(_directory, "bridge-*.log").OrderDescending(StringComparer.Ordinal).Skip(Retention))
                        File.Delete(expired);
                }
                await writer.WriteLineAsync(line);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine("Bridge file logging failed: " + exception.GetType().Name);
        }
        finally
        {
            if (writer is not null)
                await writer.DisposeAsync();
        }
    }

    private static string Sanitize(string value)
    {
        var text = SanitizeRoutes(value).Replace('\r', ' ').Replace('\n', ' ');
        return text.Length <= 4096 ? text : text[..4096];
    }

    private static string SanitizeRoutes(string value) => PrivateRoute().Replace(value, "/codex/[redacted]/v1");

    [GeneratedRegex("/codex/[0-9a-fA-F]{64}/v1")]
    private static partial Regex PrivateRoute();

    private sealed class FileLogger(BridgeFileLogger owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Information and < LogLevel.None && (category == "Bridge" || category == "CodexLocalBridge" || category.StartsWith("CodexLocalBridge.Host", StringComparison.Ordinal) || category == "Microsoft.Hosting.Lifetime");

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var message = formatter(state, null);
            owner._lines.Writer.TryWrite($"{DateTimeOffset.UtcNow:O} [{logLevel}] {category}: {Sanitize(message)}");
        }
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CodexLocalBridge.Host.Telemetry;

internal sealed class SystemMetricsReader
{
    private (ulong Total, ulong Idle)? _previousCpu;
    private readonly string? _nvidiaSmi = FindNvidiaSmi();

    public async Task<HardwareSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        double? cpu = null;
        ulong? memoryTotal = null;
        ulong? memoryUsed = null;
        try
        {
            var sample = ReadCpuTimes();
            if (sample is { } current && _previousCpu is { } previous && current.Total > previous.Total && current.Idle >= previous.Idle)
            {
                var total = current.Total - previous.Total;
                var idle = current.Idle - previous.Idle;
                if (idle <= total)
                    cpu = 100.0 * (total - idle) / total;
            }
            _previousCpu = sample;
            (memoryTotal, memoryUsed) = ReadMemory();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or OverflowException or DllNotFoundException or EntryPointNotFoundException)
        {
            _previousCpu = null;
        }

        var gpus = await ReadGpusAsync(cancellationToken);
        return new HardwareSnapshot(cpu, memoryTotal, memoryUsed, gpus, gpus.Count == 0 ? "unavailable" : "nvidia-smi");
    }

    private static (ulong Total, ulong Idle)? ReadCpuTimes()
    {
        if (OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernel, out var user))
            return (kernel.Value + user.Value, idle.Value);

        if (OperatingSystem.IsLinux())
        {
            var line = File.ReadLines("/proc/stat").FirstOrDefault();
            if (line is null)
                return null;

            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 5 || columns[0] != "cpu")
                return null;

            var values = columns.Skip(1).Take(8).Select(value => ulong.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            ulong total = 0;
            foreach (var value in values)
                total += value;
            return (total, values[3] + (values.Length > 4 ? values[4] : 0));
        }

        return null;
    }

    private static (ulong? Total, ulong? Used) ReadMemory()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref status) && status.TotalPhysical >= status.AvailablePhysical)
                return (status.TotalPhysical, status.TotalPhysical - status.AvailablePhysical);
        }
        else if (OperatingSystem.IsLinux())
        {
            ulong? total = null;
            ulong? available = null;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 2 || !ulong.TryParse(fields[1], CultureInfo.InvariantCulture, out var value))
                    continue;
                if (fields[0] == "MemTotal:")
                    total = checked(value * 1024);
                else if (fields[0] == "MemAvailable:")
                    available = checked(value * 1024);
                if (total.HasValue && available.HasValue)
                    break;
            }

            if (total is ulong t && available is ulong a && a <= t)
                return (t, t - a);
        }

        return (null, null);
    }

    private async Task<IReadOnlyList<GpuSnapshot>> ReadGpusAsync(CancellationToken cancellationToken)
    {
        if (_nvidiaSmi is null)
            return [];

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _nvidiaSmi,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        process.StartInfo.ArgumentList.Add("--query-gpu=name,memory.total,memory.used,utilization.gpu,temperature.gpu,power.draw");
        process.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");

        var started = false;
        try
        {
            started = process.Start();
            if (!started)
                return [];

            var outputTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errorTask = process.StandardError.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(deadline.Token));
            var output = await outputTask;
            if (process.ExitCode != 0 || output.Length > 32768)
                return [];

            return ParseGpuOutput(output);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            return [];
        }
        finally
        {
            if (started)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }
            }
        }
    }

    internal static IReadOnlyList<GpuSnapshot> ParseGpuOutput(string output)
    {
        var result = new List<GpuSnapshot>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(16))
        {
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 6 || string.IsNullOrWhiteSpace(fields[0]))
                continue;
            result.Add(new GpuSnapshot(fields[0], Number(fields[1]), Number(fields[2]), Number(fields[3]), Number(fields[4]), Number(fields[5])));
        }

        return result;
    }

    private static double? Number(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    private static string? FindNvidiaSmi()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")]
            : ["/usr/bin/nvidia-smi", "/usr/local/bin/nvidia-smi", "/usr/lib/wsl/lib/nvidia-smi"];
        return candidates.FirstOrDefault(path => Path.IsPathFullyQualified(path) && File.Exists(path));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);
}

namespace CodexLocalBridge.Windows.Lifecycle;

internal sealed record BackendLaunchSettings(string? Executable, string? Configuration, bool StartAutomatically)
{
    public static BackendLaunchSettings Default { get; } = new(null, null, false);

    public void Validate()
    {
        if (Executable is null || Configuration is null || !Path.IsPathFullyQualified(Executable) || !Path.IsPathFullyQualified(Configuration) || Executable.StartsWith(@"\\", StringComparison.Ordinal) || Configuration.StartsWith(@"\\", StringComparison.Ordinal) || !Path.GetFileName(Executable).Equals("llama-swap.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(Executable) || !File.Exists(Configuration))
            throw new InvalidOperationException("Select an existing local llama-swap.exe and its configuration file.");
    }
}

namespace CodexLocalBridge.Management.Persistence;

internal static class AppPaths
{
    public static string Data { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexLocalBridge");
    public static string Logs => Path.Combine(Data, "Logs");
    public static string Settings => Path.Combine(Data, "Configuration");

    public static string CodexHome
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("CODEX_HOME");
            return string.IsNullOrWhiteSpace(home) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex") : Path.GetFullPath(home);
        }
    }
}

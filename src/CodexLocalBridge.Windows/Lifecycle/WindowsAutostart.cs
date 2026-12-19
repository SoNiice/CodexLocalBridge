using Microsoft.Win32;

namespace CodexLocalBridge.Windows.Lifecycle;

internal static class WindowsAutostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "CodexLocalBridge";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key, writable: false);
            return key?.GetValue(Name) is string command && command == StartupCommand();
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key, writable: true);
        if (enabled)
            key.SetValue(Name, StartupCommand(), RegistryValueKind.String);
        else
            key.DeleteValue(Name, throwOnMissingValue: false);
    }

    private static string StartupCommand()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable) || !Path.GetFileName(executable).Equals("CodexLocalBridge.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Autostart requires the published Windows executable.");
        return "\"" + executable + "\"";
    }
}

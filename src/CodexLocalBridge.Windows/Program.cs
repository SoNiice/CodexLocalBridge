using System.Windows.Forms;
using CodexLocalBridge.Host.Persistence;
using CodexLocalBridge.Windows.Lifecycle;
using CodexLocalBridge.Windows.Tray;

namespace CodexLocalBridge.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--apply-update" && int.TryParse(args[2], out var parentProcessId))
        {
            UpdateApplier.Run(args[1], parentProcessId);
            return;
        }

        using var instance = new Mutex(true, @"Local\CodexLocalBridge.Windows", out var firstInstance);
        if (!firstInstance)
            return;

        try
        {
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, eventArgs) => BridgeFileLogger.StartupFailure("Windows UI action failed (" + eventArgs.Exception.GetType().Name + "). " + eventArgs.Exception.Message);
            using var context = new BridgeTrayContext(args);
            Application.Run(context);
        }
        catch (Exception exception)
        {
            BridgeFileLogger.StartupFailure("Windows host failed (" + exception.GetType().Name + "). " + exception.Message);
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }
}

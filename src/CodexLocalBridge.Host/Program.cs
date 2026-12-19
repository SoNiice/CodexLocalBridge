using CodexLocalBridge.Host.Persistence;

namespace CodexLocalBridge.Host;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            await using var app = BridgeApplication.Build(args);
            await app.RunAsync();
            return 0;
        }
        catch (Exception exception)
        {
            var message = "Bridge startup or shutdown failed (" + exception.GetType().Name + "). " + exception.Message;
            BridgeFileLogger.StartupFailure(message);
            Console.Error.WriteLine(message);
            return 1;
        }
    }
}

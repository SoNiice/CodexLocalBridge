namespace CodexLocalBridge.Host.Configuration;

internal sealed class BridgeStateException : InvalidOperationException
{
    public BridgeStateException(string message, Exception? innerException = null) : base(message, innerException)
    {
    }
}

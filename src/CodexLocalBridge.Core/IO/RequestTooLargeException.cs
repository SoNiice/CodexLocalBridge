namespace CodexLocalBridge.Core.IO;

internal sealed class RequestTooLargeException : IOException
{
    public RequestTooLargeException() : base("Request too large.")
    {
    }
}

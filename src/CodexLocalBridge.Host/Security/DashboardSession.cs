using System.Security.Cryptography;

namespace CodexLocalBridge.Host.Security;

internal sealed class DashboardSession
{
    private readonly byte[] _token = RandomNumberGenerator.GetBytes(32);

    public string Token => Convert.ToHexString(_token);

    public bool Authorizes(HttpRequest request)
    {
        var values = request.Headers["X-Bridge-Session"];
        if (values.Count != 1 || values[0] is not { Length: 64 } supplied)
            return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(_token, Convert.FromHexString(supplied));
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

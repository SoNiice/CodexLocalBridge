using System.Net.Http.Headers;

namespace CodexLocalBridge.Host.Backend;

internal static class BackendAuthorization
{
    public static void Apply(HttpRequestMessage request, string? apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }
}

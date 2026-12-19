using System.Net;
using CodexLocalBridge.Host.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CodexLocalBridge.Tests;

public sealed class SecurityTests
{
    [Fact]
    public void DashboardBrowserAccessDoesNotRelaxInferenceGuard()
    {
        var request = CreateRequest("/", "GET");
        request.Headers["Sec-Fetch-Site"] = "none";
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));

        request.Path = "/api/dashboard/snapshot";
        request.Headers["Sec-Fetch-Site"] = "same-origin";
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));

        request.Path = "/v1/responses";
        request.Method = "POST";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers.Remove("Sec-Fetch-Site");
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));

        request.Headers["Origin"] = "http://127.0.0.1:47110";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
    }

    [Fact]
    public void CrossOriginHostAndNonLoopbackClientsAreRejected()
    {
        var request = CreateRequest("/api/dashboard/snapshot", "GET");
        request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Site"] = "same-site";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers.Remove("Sec-Fetch-Site");
        request.Host = new HostString("example.org", 47110);
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Host = new HostString("127.0.0.1", 47110);
        request.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
    }

    [Fact]
    public void CrossPortDashboardHandoffNavigationIsAllowed()
    {
        var request = CreateRequest("/", "GET");
        request.Headers["Sec-Fetch-Site"] = "same-site";
        request.Headers["Sec-Fetch-Mode"] = "cors";
        request.Headers["Sec-Fetch-Dest"] = "empty";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Mode"] = "navigate";
        request.Headers["Sec-Fetch-Dest"] = "document";
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Site"] = "cross-origin";
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Site"] = "same-site";
        request.Path = "/api/dashboard/snapshot";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
    }

    [Fact]
    public void MutationsRequireSameOriginAndSessionToken()
    {
        var request = CreateRequest("/api/dashboard/settings", "POST");
        var session = new DashboardSession();
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Site"] = "same-origin";
        request.Headers["Origin"] = "http://127.0.0.1:47100";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Origin"] = "http://127.0.0.1:47110";
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));
        Assert.False(session.Authorizes(request));
        request.Headers["X-Bridge-Session"] = new string('a', 64);
        Assert.False(session.Authorizes(request));
        request.Headers["X-Bridge-Session"] = session.Token;
        Assert.True(session.Authorizes(request));
    }

    [Theory]
    [InlineData("/api/dashboard/backend/config/inspect")]
    [InlineData("/api/dashboard/backend/config/draft")]
    [InlineData("/api/dashboard/backend/config/save")]
    [InlineData("/api/dashboard/backend/start")]
    [InlineData("/api/dashboard/backend/stop")]
    [InlineData("/api/dashboard/backend/restart")]
    public void BackendMutationsRequireSameOriginAndSession(string path)
    {
        var request = CreateRequest(path, "POST");
        Assert.True(LoopbackGuard.IsDashboardPath(path));
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Origin"] = "http://127.0.0.1:47110";
        request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.False(LoopbackGuard.IsAllowed(request, 47110));
        request.Headers["Sec-Fetch-Site"] = "same-origin";
        Assert.True(LoopbackGuard.IsAllowed(request, 47110));
        var session = new DashboardSession();
        Assert.False(session.Authorizes(request));
        request.Headers["X-Bridge-Session"] = session.Token;
        Assert.True(session.Authorizes(request));
    }

    private static HttpRequest CreateRequest(string path, string method)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Host = new HostString("127.0.0.1", 47110);
        context.Request.Path = path;
        context.Request.Method = method;
        return context.Request;
    }
}

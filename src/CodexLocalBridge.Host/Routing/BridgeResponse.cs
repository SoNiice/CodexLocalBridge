namespace CodexLocalBridge.Host.Routing;

internal static class BridgeResponse
{
    public static async Task FailAsync(HttpContext context, int status, string message)
    {
        if (context.RequestAborted.IsCancellationRequested)
            return;

        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            await context.Response.WriteAsJsonAsync(new
            {
                error = new
                {
                    message,
                    type = "bridge_error"
                }
            }, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (IOException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
    }
}

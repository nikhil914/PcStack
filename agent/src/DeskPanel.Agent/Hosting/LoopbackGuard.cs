namespace DeskPanel.Agent.Hosting;

/// <summary>
/// Blocks browser pages on other sites from using the loopback API: DNS rebinding (wrong Host),
/// cross-site form posts and fetches (foreign Origin or Sec-Fetch-Site), and simple-request
/// bodies that skip the CORS preflight (non-JSON content types on API writes).
/// </summary>
public static class LoopbackGuard
{
    public static (int Status, string Reason)? Check(HttpContext context, int port)
    {
        if (!IsAllowedHost(context.Request.Host.Value, port))
        {
            return (StatusCodes.Status403Forbidden, "host");
        }

        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return null;
        }

        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0)
        {
            if (!IsAllowedOrigin(origin, port))
            {
                return (StatusCodes.Status403Forbidden, "origin");
            }
        }
        else
        {
            var site = context.Request.Headers["Sec-Fetch-Site"].ToString();
            if (site.Length > 0 && site is not ("same-origin" or "none"))
            {
                return (StatusCodes.Status403Forbidden, "origin");
            }
        }

        var path = context.Request.Path.Value ?? "";
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) && !IsJson(context.Request.ContentType))
        {
            return (StatusCodes.Status415UnsupportedMediaType, "contentType");
        }

        return null;
    }

    public static bool IsAllowedHost(string? host, int port) =>
        host is not null && (
            host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) ||
            host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase) ||
            host.Equals($"[::1]:{port}", StringComparison.OrdinalIgnoreCase));

    private static bool IsAllowedOrigin(string origin, int port) =>
        origin.Equals($"http://127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) ||
        origin.Equals($"http://localhost:{port}", StringComparison.OrdinalIgnoreCase) ||
        origin.Equals($"http://[::1]:{port}", StringComparison.OrdinalIgnoreCase);

    private static bool IsJson(string? contentType) =>
        contentType is not null &&
        contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase);
}

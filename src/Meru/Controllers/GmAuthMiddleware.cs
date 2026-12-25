using System.Net;
using System.Security.Cryptography;
using System.Text;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// /api/gm/* is only for the Meru GM Tools: requests from this PC with the X-GM-Token the GM Tools started the server with
/// (MERU_GM_TOKEN). Without that variable (server started by hand) the GM API does not exist.
/// Inside the Android game there is no GM Tools: its own page (portal/gm.html) calls it. The header keeps other web pages out, as a
/// browser does not let them send it, and so does the host name.
/// </summary>
public sealed class GmAuthMiddleware(RequestDelegate next, IConfiguration config, MeruPaths paths)
{
    private readonly byte[]? _token = config["MERU_GM_TOKEN"] is { Length: >= 24 } t ? Encoding.UTF8.GetBytes(t) : null;

    public Task InvokeAsync(HttpContext ctx)
    {
        if (!ctx.Request.Path.StartsWithSegments("/api/gm")) return next(ctx);
        if (paths.Phone && ctx.Connection.RemoteIpAddress is { } phone && IPAddress.IsLoopback(phone) && ctx.Request.Host.Host == "127.0.0.1" && ctx.Request.Headers.ContainsKey("X-Meru-Phone"))
            return next(ctx);
        if (_token is null || ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(ctx.Request.Headers["X-GM-Token"].ToString()), _token))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        return next(ctx);
    }
}

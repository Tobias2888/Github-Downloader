using System.Security.Claims;
using GithubDownloader.Core.Daemon;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace GithubDownloader.Daemon.Hosting;

/// <summary>
/// Tells requests from the local socket or pipe apart from network requests. Only the daemon's own user can open the
/// socket, so its requests need no login. The mark is set where the connection is accepted, never from the request.
/// </summary>
public static class ConnectionTrust
{
    private static readonly object LocalMark = new();

    public static void MarkAsLocal(ListenOptions options) => options.Use((ConnectionDelegate next) => (ConnectionContext connection) =>
    {
        connection.Items[LocalMark] = true;
        return next(connection);
    });

    public static bool IsLocal(this HttpContext context) =>
        context.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(LocalMark) == true;

    /// <summary>The interface that sent the request: desktop or cli over the socket, everything else is the web UI.</summary>
    public static string Origin(this HttpContext context) =>
        context.IsLocal() ? context.Request.Headers[DaemonEndpoint.ClientHeader].ToString() switch
        {
            "desktop" => "desktop",
            _ => "cli"
        } : "web";

    /// <summary>The ID of the client that sent the request; browsers cannot set headers on event connections.</summary>
    public static string? ClientId(this HttpContext context)
    {
        string id = context.Request.Headers[DaemonEndpoint.ClientIdHeader].ToString();
        if (id.Length == 0) id = context.Request.Query["clientId"].ToString();
        // Too short to be random means that others could guess it and answer this client's questions.
        return id.Length is >= 16 and <= 64 ? id : null;
    }

    /// <summary>Signs in requests from the socket as the daemon's own user.</summary>
    public static Task SignInLocalRequests(HttpContext context, RequestDelegate next)
    {
        if (context.IsLocal())
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, Environment.UserName)], "socket"));
        return next(context);
    }
}

/// <summary>For requests that name files on this computer or control the daemon: never over the network.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class LocalOnlyAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!context.HttpContext.IsLocal()) context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
    }
}

namespace GithubDownloader.Daemon.Services;

/// <summary>Keeps everything except the login page behind the login.</summary>
public static class LoginGate
{
    public const string LoginPage = "/login.html";

    private static readonly HashSet<string> PublicPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        LoginPage, "/login.js", "/styles.css", "/api/auth/login", "/api/auth/logout", "/health"
    };

    public static bool IsPublic(PathString path) => PublicPaths.Contains(path.Value ?? "");

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (context.User.Identity?.IsAuthenticated == true || IsPublic(context.Request.Path))
        {
            await next(context);
            return;
        }

        if (context.Request.Path.StartsWithSegments("/api") || !HttpMethods.IsGet(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        context.Response.Redirect(LoginPage);
    }
}

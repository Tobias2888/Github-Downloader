using System.Security.Claims;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Services;
using LoggerLib;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
public class AuthController : ControllerBase
{
    private readonly LoginService _login;

    public AuthController(LoginService login)
    {
        _login = login;
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [ProducesResponseType(typeof(AuthStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        string client = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        // PAM blocks (and delays failed attempts on purpose), so keep it off the request thread.
        LoginResult result = await Task.Run(() => _login.Login(request.UserName, request.Password, client));
        switch (result)
        {
            case LoginResult.Success:
                ClaimsIdentity identity = new([new Claim(ClaimTypes.Name, request.UserName!)], CookieAuthenticationDefaults.AuthenticationScheme);
                await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
                _ = Logger.LogI($"Web UI login: {request.UserName} from {client}");
                return Ok(new AuthStatusResponse(true, request.UserName));
            case LoginResult.NotAllowed:
                _ = Logger.LogW($"Web UI login refused, user not in an allowed group: {request.UserName} from {client}");
                return StatusCode(StatusCodes.Status403Forbidden, new ErrorResponse("Login failed",
                    $"This account may not use the web UI. Allowed groups: {string.Join(", ", _login.AllowedGroups)}"));
            case LoginResult.TooManyAttempts:
                _ = Logger.LogW($"Web UI login blocked after too many failed attempts from {client}");
                return StatusCode(StatusCodes.Status429TooManyRequests, new ErrorResponse("Login failed",
                    "Too many failed attempts. Try again later."));
            default:
                _ = Logger.LogW($"Web UI login failed from {client}");
                return Unauthorized(new ErrorResponse("Login failed", "Wrong user name or password."));
        }
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }

    [HttpGet("me")]
    [ProducesResponseType(typeof(AuthStatusResponse), StatusCodes.Status200OK)]
    public ActionResult<AuthStatusResponse> Me()
    {
        return Ok(new AuthStatusResponse(true, User.Identity?.Name));
    }
}

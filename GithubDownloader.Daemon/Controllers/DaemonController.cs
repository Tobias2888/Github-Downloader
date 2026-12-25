using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/daemon")]
[Produces("application/json")]
public sealed class DaemonController(DaemonState state, WebAccess web, DaemonLifetime lifetime) : ControllerBase
{
    [HttpGet]
    public DaemonStatusResponse Get() => state.GetStatus();

    [HttpPatch("web")]
    public WebAccessResponse UpdateWeb(UpdateWebAccessRequest request) => web.Update(request);

    /// <summary>Stops the daemon. A running package installation is finished first.</summary>
    [LocalOnly]
    [HttpPost("stop")]
    public IActionResult Stop()
    {
        lifetime.Stop(HttpContext.Origin());
        return Accepted();
    }

    /// <summary>Restarts the daemon as soon as no job is waiting or running, for example after an update.</summary>
    [LocalOnly]
    [HttpPost("restart")]
    public IActionResult Restart()
    {
        lifetime.RestartWhenIdle(HttpContext.Origin());
        return Accepted();
    }
}

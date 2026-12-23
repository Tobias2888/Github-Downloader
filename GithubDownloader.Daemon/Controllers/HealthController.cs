using GithubDownloader.Core;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/health")]
[Produces("application/json")]
public sealed class HealthController(RepositoryService repositories) : ControllerBase
{
    [HttpGet]
    public HealthResponse Get() => new("Healthy", AppInfo.Version, repositories.Select(null).Length, DateTime.UtcNow);
}

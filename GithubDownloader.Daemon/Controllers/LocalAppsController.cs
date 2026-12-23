using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Enums;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Models;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

/// <summary>Apps installed from local files. Installing and uninstalling them are jobs.</summary>
[ApiController]
[Route("api/local-apps")]
[Produces("application/json")]
public sealed class LocalAppsController(JobQueue queue, EventHub events) : ControllerBase
{
    [HttpGet]
    public IReadOnlyList<LocalApp> GetAll() => LocalApps.Store.Read();

    [LocalOnly]
    [HttpPatch("{id}")]
    public async Task<LocalApp> Update(string id, UpdateLocalAppRequest request)
    {
        LocalApp app = JobService.FindLocalApp(id);
        if (!queue.IsIdle) throw new BusyException();
        LocalAppManager manager = new(new InstallationContext(Platform.Terminal));
        try
        {
            if (request.DesktopEntryName is not null) await manager.SetDesktopEntryNameAsync(app, request.DesktopEntryName, _ => { });
            if (request.DesktopEntryArguments is not null) await manager.SetDesktopEntryArgumentsAsync(app, request.DesktopEntryArguments, _ => { });
            if (request.IconPath is not null) await manager.SetArchiveIconAsync(app, request.IconPath, _ => { });
        }
        finally { events.LocalAppsChanged(); }
        return JobService.FindLocalApp(id);
    }

    /// <summary>Forgets the app and deletes its saved installers; the app itself stays installed.</summary>
    [HttpDelete("{id}")]
    public IActionResult Remove(string id)
    {
        JobService.FindLocalApp(id);
        if (!queue.IsIdle) throw new BusyException();
        LocalApps.Store.Remove(id);
        events.LocalAppsChanged();
        return NoContent();
    }
}

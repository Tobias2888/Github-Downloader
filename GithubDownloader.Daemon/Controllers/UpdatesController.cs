using System.Diagnostics;
using System.Runtime.InteropServices;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

/// <summary>Starts jobs and waits for their end. New clients start jobs themselves and follow the events.</summary>
[ApiController]
[Route("api/updates")]
[Produces("application/json")]
public sealed class UpdatesController(JobService jobs, JobQueue queue, RepositoryService repositories) : ControllerBase
{
    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

    [HttpGet("progress")]
    public OperationProgressResponse GetProgress()
    {
        IReadOnlyList<Job> all = queue.Jobs;
        Job? job = all.FirstOrDefault(candidate => candidate.State == JobState.Running) ?? all.LastOrDefault();
        return (job?.Tracker ?? new OperationTracker()).Snapshot();
    }

    /// <summary>Whether installing needs the sudo password.</summary>
    [HttpGet("rootstatus")]
    public async Task<RootStatusResponse> GetRootStatus()
    {
        bool isLinux = OperatingSystem.IsLinux();
        bool isRoot = isLinux && geteuid() == 0;
        return new RootStatusResponse(isLinux, isRoot, isLinux && !isRoot && !await CanUseSudoWithoutPasswordAsync());
    }

    private static async Task<bool> CanUseSudoWithoutPasswordAsync()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo("/usr/bin/sudo", ["-n", "true"])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            });
            if (process is null) return false;
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                process.Kill();
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    [HttpPost("search")]
    public async Task<SearchUpdatesResponse> SearchUpdates(SearchUpdatesRequest request)
    {
        // Failed checks are part of the answer's progress; the known releases are still valid.
        await RunAsync(new StartJobRequest(JobKinds.Search, request.RepoUrls));
        List<RepoUpdateInfo> updates = repositories.Select(request.RepoUrls).Select(repo => new RepoUpdateInfo(repo.Url, repo.Name,
            repo.CurrentVersion, repo.Tag, !repo.IsUpToDate && repo.Tag.Length > 0, repo.AssetNames.ToList(), repo.LatestChangelog)).ToList();
        return new SearchUpdatesResponse(updates, updates.Count);
    }

    [HttpPost("install")]
    public async Task<ActionResult<InstallResponse>> Install(InstallRequest request)
    {
        if (request.RepoUrls.Count == 0) throw new ArgumentException("Choose at least one repository.");
        Job job = await RunAsync(new StartJobRequest(request.DownloadAnyways ? JobKinds.Reinstall : JobKinds.Update, request.RepoUrls,
            SkipExcluded: !request.DownloadAnyways, Password: request.Password));
        if (job.State != JobState.Succeeded)
            return BadRequest(new ErrorResponse(job.State == JobState.Cancelled ? "The operation was cancelled" : "Failed to install assets", job.Error));

        JobItemResult[] done = job.Results.Where(result => result.Status == HistoryStatus.Succeeded).ToArray();
        List<InstalledAsset> installed = done.Where(result => !result.DownloadOnly)
            .Select(result => repositories.Find(result.RepoUrl)).OfType<Repo>()
            .Select(repo => new InstalledAsset(repo.Url, repo.Name, repo.SelectedAssetName, repo.Tag, repo.DownloadPath)).ToList();
        int saved = done.Count(result => result.DownloadOnly);
        return new InstallResponse(true, done.Length > 0 ? $"{installed.Count} installed, {saved} files saved." : "Everything is up to date", installed);
    }

    private async Task<Job> RunAsync(StartJobRequest request)
    {
        Job job = jobs.Start(request, HttpContext.Origin(), HttpContext.ClientId());
        // The job belongs to the daemon and goes on when the browser is closed.
        await job.Completion.WaitAsync(HttpContext.RequestAborted);
        return job;
    }
}

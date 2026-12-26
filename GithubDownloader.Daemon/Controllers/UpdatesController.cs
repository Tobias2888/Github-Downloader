using System.Diagnostics;
using System.Runtime.InteropServices;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Operations;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/updates")]
[Produces("application/json")]
public sealed class UpdatesController(RepositoryService repositories) : ControllerBase
{
    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

    /// <summary>What updating or reinstalling would do. Only reads releases from the platforms.</summary>
    [HttpPost("preview")]
    public async Task<PreviewUpdatesResponse> Preview(PreviewUpdatesRequest request)
    {
        bool all = request.RepoUrls is not { Count: > 0 };
        if (request.AllowSkipped && request.RepoUrls is not { Count: 1 }) throw new ArgumentException("Choose one repository to install a skipped version.");
        Repo[] repos = repositories.Select(request.RepoUrls);
        if (!all && repos.Length == 0) throw new KeyNotFoundException("This repository is not tracked.");
        List<UpdatePreview> previews = [];
        foreach (Repo repo in repos)
        {
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            previews.Add(await UpdatePreviews.CreateAsync(repo, request.Reinstall, respectExclusion: all, request.AllowSkipped));
        }
        return new PreviewUpdatesResponse(previews);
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
}

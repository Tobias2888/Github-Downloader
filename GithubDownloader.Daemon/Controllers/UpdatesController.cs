using System.Diagnostics;
using System.Runtime.InteropServices;
using GithubDownloader.Core.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/updates")]
[Produces("application/json")]
public sealed class UpdatesController : ControllerBase
{
    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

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

using GithubDownloader.Cli.Args;
using GithubDownloader.Client;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Cli;

/// <summary>sudo cannot ask in the daemon, which has no terminal, so this program asks before the job starts.</summary>
internal static class SudoPassword
{
    internal static async Task<string?> AskIfNeededAsync(DaemonClient client)
    {
        // Without a terminal nobody can answer; sudo then explains why the installation failed.
        if (Console.IsInputRedirected || !(await client.GetRootStatusAsync()).RequiresPassword) return null;
        return ArgPat.ReadHidden($"[sudo] password for {Environment.UserName}: ");
    }

    /// <summary>Whether updating the repository runs a package manager.</summary>
    internal static bool InstallsPackage(Repo repo, bool reinstall, bool allowSkipped) =>
        (allowSkipped || !repo.IsOfferedVersionSkipped) && (reinstall || !repo.IsUpToDate && repo.Tag.Length > 0) && !repo.IsDownloadOnly
        && (InstallationManager.CanInstallDebianPackages && Path.GetExtension(repo.SelectedAssetName).Equals(".deb", StringComparison.OrdinalIgnoreCase)
            || InstallationManager.CanInstallArchPackages && InstallationManager.IsArchPackageFile(repo.SelectedAssetName));
}

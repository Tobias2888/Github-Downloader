using System.Text.Json;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Enums;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Operations;

/// <summary>Finds out what an update would do. Asks the platform for its releases, but downloads, installs and saves nothing.</summary>
public static class UpdatePreviews
{
    public static async Task<UpdatePreview> CreateAsync(Repo tracked, bool reinstall, bool respectExclusion, bool allowSkipped)
    {
        // A copy, because checking replaces the release information of the repository.
        Repo repo;
        lock (UpdateManager.RepositoriesLock) repo = JsonSerializer.Deserialize<Repo>(JsonSerializer.Serialize(tracked))!;
        string last = "";
        bool isChecked = await UpdateManager.SearchForUpdates(repo, message => last = message);
        return Describe(repo, reinstall, respectExclusion, allowSkipped, isChecked ? null : last);
    }

    /// <param name="checkError">Why the newest release is not known; the update would then use the last known one.</param>
    internal static UpdatePreview Describe(Repo repo, bool reinstall, bool respectExclusion, bool allowSkipped, string? checkError = null)
    {
        UpdatePreview Result(string status, string message, string? file = null, string? action = null) =>
            new(repo.Id, repo.Name, status, repo.CurrentVersion, repo.Tag, file, action, message, checkError);

        if (respectExclusion && repo.ExcludedFromDownloadAll) return Result("excluded", "Excluded from updating all repositories.");
        if (repo.Tag.Length == 0) return Result("noRelease", repo.ReleaseStatus);
        if (repo.IsOfferedVersionSkipped && !allowSkipped) return Result("skippedVersion", $"{repo.Tag} is marked as skipped.");
        if (!reinstall && repo.IsUpToDate) return Result("upToDate", $"{repo.CurrentVersion} is the offered version.");
        string file = repo.SelectedAssetName;
        if (file.Length == 0) return Result("noFile", repo.AssetSelectionStatus);
        (string action, string message) = DescribeAction(repo, file);
        return Result(reinstall ? "reinstall" : "update", message, file, action);
    }

    private static (string Action, string Message) DescribeAction(Repo repo, string file)
    {
        bool extract = repo.AutoExtract && ArchiveExtractor.IsSupportedArchive(file);
        string destination = Path.Join(repo.DownloadPath, repo.NewFileName.Length == 0 ? file : repo.NewFileName);
        if (extract)
        {
            return ("extract", OperatingSystem.IsLinux() && repo.CreateArchiveLauncher
                ? $"Extract {file} as an application with a menu entry" : $"Extract {file} to {repo.ExtractionDirectory}");
        }
        if (!PackageInstaller.IsInstallerAsset(file)) return ("save", $"Save {file} as {destination}");
        (string Action, string Message) install = InstallationKinds.FromAsset(file, extract: false) switch
        {
            InstallationKind.Debian => ("installDeb", $"Install {file} with apt-get"),
            InstallationKind.Arch => ("installArch", $"Install {file} with pacman"),
            InstallationKind.AppImage => ("installAppImage", $"Install {file} as an application with a menu entry"),
            _ => ("runInstaller", $"Start the installer {file}")
        };
        return repo.SaveFileAnyway ? (install.Action, $"{install.Message} and save it as {destination}") : install;
    }
}

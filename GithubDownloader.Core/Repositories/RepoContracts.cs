using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Core.Repositories;

/// <summary>Translates between the repository model and the form the daemon sends to its clients.</summary>
public static class RepoContracts
{
    public static RepoResponse ToResponse(Repo repo) => new(
        repo.Url,
        repo.Name,
        repo.Description,
        repo.DownloadAssetIndex,
        repo.AssetNames.ToList(),
        repo.DownloadUrls.ToList(),
        repo.Tag,
        repo.CurrentInstallTag,
        repo.TargetTag,
        repo.Tags.ToList(),
        repo.ReleaseDate,
        repo.GitHubLink,
        repo.LatestChangelog,
        repo.IsUpToDate,
        repo.DownloadPath,
        repo.SaveFileAnyway,
        repo.NewFileName,
        repo.ExcludedFromDownloadAll,
        repo.IsSelected,
        repo.AutoExtract,
        repo.ExtractionDirectory,
        repo.AssetName,
        repo.AssetRule,
        repo.AssetRuleMatches,
        repo.AssetSelectionStatus,
        repo.LastDownloadTag,
        repo.CurrentVersion,
        repo.IncludePrereleases,
        repo.HasRelease,
        repo.ReleaseStatus,
        repo.SavedDownloadAssetIndex,
        AssetSelection.GetDefaultRule(),
        repo.DesktopEntryArguments,
        repo.CreateArchiveLauncher,
        repo.InstalledDebianPackage,
        repo.InstalledArchPackage,
        repo.InstalledAppImageId,
        repo.ArchiveInstallation,
        repo.Id,
        repo.Provider,
        repo.SkippedTags.ToList(),
        repo.HasUpdate,
        repo.IsOfferedVersionSkipped,
        repo.AssetNote);

    public static Repo ToRepo(RepoResponse response)
    {
        Repo repo = new() { Url = response.Url, Name = response.Name, Id = response.Id };
        Apply(response, repo);
        return repo;
    }

    /// <summary>Updates a repository in place, so that views bound to it only refresh what changed.</summary>
    public static void Apply(RepoResponse response, Repo repo)
    {
        repo.Id = response.Id;
        repo.Name = response.Name;
        repo.Provider = response.Provider;
        repo.AssetNote = response.AssetNote;
        repo.Description = response.Description;
        repo.GitHubLink = response.GitHubLink;
        repo.IncludePrereleases = response.IncludePrereleases;
        if (!repo.Tags.SequenceEqual(response.Tags)) repo.Tags = response.Tags.ToList();
        repo.TargetTag = response.TargetTag;
        repo.SkippedTags = response.SkippedTags?.ToList() ?? [];
        repo.LatestChangelog = response.LatestChangelog;
        repo.ReleaseDate = response.ReleaseDate;
        repo.HasRelease = response.HasRelease;

        if (repo.SavedDownloadAssetIndex != response.SavedDownloadAssetIndex
            || !repo.AssetNames.SequenceEqual(response.AssetNames) || !repo.DownloadUrls.SequenceEqual(response.DownloadUrls))
        {
            // Replacing the assets also announces the changed index.
            repo.SavedDownloadAssetIndex = response.SavedDownloadAssetIndex;
            repo.ReplaceAssets(response.AssetNames, response.DownloadUrls);
        }
        repo.AssetRule = response.AssetRule;

        repo.DownloadPath = response.DownloadPath;
        repo.SaveFileAnyway = response.SaveFileAnyway;
        repo.NewFileName = response.NewFileName;
        repo.ExcludedFromDownloadAll = response.ExcludedFromDownloadAll;
        repo.AutoExtract = response.AutoExtract;
        repo.CreateArchiveLauncher = response.CreateArchiveLauncher;
        repo.DesktopEntryArguments = response.DesktopEntryArguments;
        repo.InstalledDebianPackage = response.InstalledDebianPackage;
        repo.InstalledArchPackage = response.InstalledArchPackage;
        repo.InstalledAppImageId = response.InstalledAppImageId;
        repo.ArchiveInstallation = response.ArchiveInstallation;
        repo.LastDownloadTag = response.LastDownloadTag;
        repo.CurrentInstallTag = response.CurrentInstallTag;
        repo.Tag = response.Tag;
    }
}

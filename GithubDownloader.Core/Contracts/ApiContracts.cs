using GithubDownloader.Core.Downloads;
using System.ComponentModel.DataAnnotations;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Contracts;

public record AddRepoRequest(
    [Required] string RepoUrl
);

public record AddRepoByNameRequest(
    [Required] string PublisherName,
    [Required] string RepoName
);

public record RepoResponse(
    string Url,
    string Name,
    string Description,
    int DownloadAssetIndex,
    List<string> AssetNames,
    List<string> DownloadUrls,
    string Tag,
    string CurrentInstallTag,
    string TargetTag,
    List<string> Tags,
    string ReleaseDate,
    string GitHubLink,
    string LatestChangelog,
    bool IsUpToDate,
    string DownloadPath,
    bool SaveFileAnyway,
    string NewFileName,
    bool ExcludedFromDownloadAll,
    bool IsSelected,
    bool AutoExtract,
    string ExtractionDirectory,
    string AssetName,
    string AssetRule,
    List<string> AssetRuleMatches,
    string AssetSelectionStatus,
    string LastDownloadTag = "",
    string CurrentVersion = "",
    bool IncludePrereleases = false,
    bool HasRelease = true,
    string ReleaseStatus = "",
    int SavedDownloadAssetIndex = -1,
    string DefaultAssetRule = "",
    string DesktopEntryArguments = "",
    bool CreateArchiveLauncher = true,
    string InstalledDebianPackage = "",
    string InstalledArchPackage = "",
    string InstalledAppImageId = "",
    LocalApp? ArchiveInstallation = null
);

/// <summary>Changes only the given values.</summary>
public record UpdateRepoRequest(
    string? DownloadPath = null,
    bool? SaveFileAnyway = null,
    string? NewFileName = null,
    bool? ExcludedFromDownloadAll = null,
    string? TargetTag = null,
    int? DownloadAssetIndex = null,
    bool? AutoExtract = null,
    string? AssetRule = null,
    bool? IncludePrereleases = null,
    bool? CreateArchiveLauncher = null,
    string? DesktopEntryArguments = null
);

public record ReposListResponse(
    List<RepoResponse> Repos,
    int TotalCount
);

public record AssetRulePreviewRequest(string AssetRule);
public record AssetRulePreviewResponse(List<string> Matches, string Status);

/// <param name="Installers">Which saved installers of local apps to include: none, newest or all.</param>
public record ExportConfigRequest(
    [Required] string DestinationPath,
    string Installers = "none"
);

public record ImportConfigRequest(
    [Required] string SourcePath
);

public record ConfigOperationResponse(
    bool Success,
    string Message
);

public record SearchUpdatesRequest(
    List<string>? RepoUrls = null
);

public record SearchUpdatesResponse(
    List<RepoUpdateInfo> Updates,
    int TotalChecked
);

public record RepoUpdateInfo(
    string RepoUrl,
    string RepoName,
    string CurrentTag,
    string LatestTag,
    bool HasUpdate,
    List<string> AssetNames,
    string? Changelog
);

public record DownloadRequest(
    List<string> RepoUrls,
    bool DownloadAnyways = false
);

public record DownloadProgress(
    string RepoUrl,
    string RepoName,
    double ProgressPercent,
    string Status
);

public record DownloadResponse(
    bool Success,
    string Message,
    List<DownloadedAsset> DownloadedAssets
);

public record DownloadedAsset(
    string RepoUrl,
    string RepoName,
    string AssetName,
    string Tag,
    string LocalPath,
    bool Installed
);

public record InstallRequest(
    List<string> RepoUrls,
    bool DownloadAnyways = false,
    string? Password = null
);

public record RootStatusResponse(
    bool IsLinux,
    bool IsRoot,
    bool RequiresPassword
);

public record InstallResponse(
    bool Success,
    string Message,
    List<InstalledAsset> InstalledAssets
);

public record InstalledAsset(
    string RepoUrl,
    string RepoName,
    string AssetName,
    string Tag,
    string LocalPath
);

public record HealthResponse(
    string Status,
    string Version,
    int RepoCount,
    DateTime Timestamp
);

public record SetPatRequest(
    [Required] string Pat
);

/// <param name="Locked">The keyring that would hold the token is locked, so it is not known whether there is one.</param>
public record PatStatusResponse(
    bool HasPat,
    bool Locked = false
);

public record SettingsInfoResponse(
    string Version,
    int RepoCount
);

public record CrashReportsResponse(
    string? Level,
    string? CustomServer,
    string? Server,
    string DefaultServer,
    string Question,
    string Details
);

public record SetCrashReportsRequest(
    string Level,
    string? CustomServer
);

public record ClearDataResponse(
    bool Success,
    string Message
);

public record ErrorResponse(
    string Error,
    string? Details = null
);

public record OperationLogEntry(
    DateTime Timestamp,
    string Message,
    string Level,
    long Sequence = 0
);

public record OperationProgressResponse(
    bool IsRunning,
    string Title,
    string Status,
    double? Percent,
    bool Indeterminate,
    int CompletedItems,
    int TotalItems,
    DateTime? StartedAt,
    DateTime? FinishedAt,
    bool? Success,
    string? Error,
    List<OperationLogEntry> Logs,
    GithubDownloader.Core.Downloads.DownloadProgress? Transfer = null,
    string? CurrentItem = null
);

public record LoginRequest(
    string? UserName,
    string? Password
);

public record AuthStatusResponse(
    bool Authenticated,
    string? UserName
);

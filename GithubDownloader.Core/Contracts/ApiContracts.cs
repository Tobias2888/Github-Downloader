using GithubDownloader.Core.Downloads;
using System.ComponentModel.DataAnnotations;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;

namespace GithubDownloader.Core.Contracts;

/// <param name="Provider">The platform; null to recognize it from the address.</param>
public record AddRepoRequest(
    [Required] string RepoUrl,
    ProviderKind? Provider = null
);

/// <param name="PublisherName">The owner; on GitLab also a group with its subgroups, such as group/subgroup.</param>
/// <param name="Provider">The platform. Without a server, its public one is meant, and without both GitHub.</param>
/// <param name="Server">The address of another server.</param>
public record AddRepoByNameRequest(
    [Required] string PublisherName,
    [Required] string RepoName,
    ProviderKind? Provider = null,
    string? Server = null
);

/// <param name="Id">Names the entry for good; accepted wherever an address of a repository is.</param>
/// <param name="GitHubLink">Its web page, on whichever platform.</param>
/// <param name="HasUpdate">There is a version to update to that the user has not skipped.</param>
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
    LocalApp? ArchiveInstallation = null,
    string Id = "",
    ProviderKind Provider = ProviderKind.GitHub,
    List<string>? SkippedTags = null,
    bool HasUpdate = false,
    bool IsOfferedVersionSkipped = false,
    string AssetNote = ""
);

/// <summary>Changes only the given values.</summary>
/// <param name="SkipTag">A version that is not offered any more.</param>
/// <param name="UnskipTag">A skipped version that may be offered again.</param>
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
    string? DesktopEntryArguments = null,
    string? SkipTag = null,
    string? UnskipTag = null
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

public record RootStatusResponse(
    bool IsLinux,
    bool IsRoot,
    bool RequiresPassword
);

public record HealthResponse(
    string Status,
    string Version,
    int RepoCount,
    DateTime Timestamp
);

/// <param name="Server">The address of the server the token is for; null for GitHub.</param>
/// <param name="Provider">The server's platform; null to recognize it.</param>
public record SetPatRequest(
    [Required] string Pat,
    string? Server = null,
    ProviderKind? Provider = null
)
{
    // Records print every property by default.
    public override string ToString() => nameof(SetPatRequest);
}

public record TokenServerResponse(ProviderKind Provider, string Address);

/// <param name="HasPat">Whether there is a token for GitHub.</param>
/// <param name="Locked">The keyring that would hold the token is locked, so it is not known whether there is one.</param>
/// <param name="Servers">The other servers a token was saved for.</param>
public record PatStatusResponse(
    bool HasPat,
    bool Locked = false,
    List<TokenServerResponse>? Servers = null
);

/// <param name="RepoUrls">IDs or addresses of the repositories; null or empty for all.</param>
/// <param name="AllowSkipped">See <see cref="StartJobRequest"/>.</param>
public record PreviewUpdatesRequest(
    List<string>? RepoUrls = null,
    bool Reinstall = false,
    bool AllowSkipped = false
);

/// <summary>What an update would do with one repository.</summary>
/// <param name="Status">update, reinstall, upToDate, excluded, skippedVersion, noRelease or noFile.</param>
/// <param name="Action">extract, installDeb, installArch, installAppImage, runInstaller or save; null if nothing would be done.</param>
/// <param name="Message">What would be done, or why nothing would be.</param>
/// <param name="CheckError">Why the newest release is not known; the rest then describes the last known one.</param>
public record UpdatePreview(
    string RepoId,
    string Name,
    string Status,
    string InstalledVersion,
    string OfferedVersion,
    string? FileName,
    string? Action,
    string Message,
    string? CheckError = null
);

public record PreviewUpdatesResponse(List<UpdatePreview> Repositories);

/// <param name="PrivacyNotice">Its web address.</param>
/// <param name="InstallId">The ID that logs carry; null if none was saved yet.</param>
public record CrashReportsResponse(
    string? Level,
    string? CustomServer,
    string? Server,
    string DefaultServer,
    string Question,
    string Details,
    string PrivacyNotice,
    string? InstallId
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

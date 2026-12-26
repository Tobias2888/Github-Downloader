using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Contracts;

public static class ContractJson
{
    /// <summary>The JSON format of the daemon's API and events.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

public static class JobKinds
{
    public const string Search = "search";
    public const string Update = "update";
    public const string Reinstall = "reinstall";
    public const string Download = "download";
    public const string Uninstall = "uninstall";
    public const string InstallLocal = "installLocal";
    public const string ReinstallLocal = "reinstallLocal";
    public const string InstallLocalVersion = "installLocalVersion";
    public const string AddLocalVersion = "addLocalVersion";
    public const string UninstallLocal = "uninstallLocal";
    public const string Import = "import";
}

public static class JobStates
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <param name="RepoUrls">IDs or addresses of the repositories to work on; null or empty for all.</param>
/// <param name="CheckFirst">Look for new releases before updating or reinstalling.</param>
/// <param name="SkipExcluded">Leave out repositories excluded from "Update all". By default only when updating several.</param>
/// <param name="LocalAppId">The local app to reinstall, change or uninstall.</param>
/// <param name="Path">A file on the daemon's computer; only accepted from apps on the same computer.</param>
/// <param name="PackageName">The package to uninstall, if it is not known.</param>
/// <param name="AllowSkipped">Install a version the user has marked as skipped. Only for a single repository, after a visible hint.</param>
/// <param name="Password">The sudo password; used for this job only and never stored or logged.</param>
public sealed record StartJobRequest(
    [Required] string Kind,
    List<string>? RepoUrls = null,
    bool CheckFirst = false,
    bool? SkipExcluded = null,
    string? LocalAppId = null,
    string? Path = null,
    string? ExtractionDirectory = null,
    string? PackageName = null,
    string? Password = null,
    bool AllowSkipped = false
)
{
    // Records print every property by default.
    public override string ToString() => $"{nameof(StartJobRequest)} {{ Kind = {Kind} }}";
}

/// <param name="Answer">One of the question's choices, or null to refuse.</param>
public sealed record AnswerJobRequest([Required] string PromptId, string? Answer);

/// <param name="Text">What the question is about, such as the folder of the extracted files.</param>
public sealed record JobPromptResponse(string Id, string Kind, string Text, List<string> Choices);

/// <summary>What happened to one repository of a job.</summary>
/// <param name="Message">Why it failed or was left out, if that is known.</param>
public sealed record JobItemResult(string RepoUrl, string Name, HistoryStatus Status, string Tag, bool DownloadOnly, string RepoId = "", string? Message = null);

/// <param name="Origin">The interface that started the job: desktop, cli, web or auto.</param>
/// <param name="Targets">IDs of repositories or local apps, or file paths.</param>
/// <param name="Prompt">The open question, only for the client that started the job; others see WaitingForInput.</param>
/// <param name="Progress">
/// In an event, its log holds only the lines since the job's previous event. Lines have ascending sequence numbers,
/// so a client can skip the ones it already has from the snapshot.
/// </param>
public sealed record JobResponse(
    string Id,
    string Kind,
    List<string> Targets,
    string Title,
    string Origin,
    string State,
    DateTime CreatedAt,
    string? Error,
    bool WaitingForInput,
    JobPromptResponse? Prompt,
    OperationProgressResponse Progress,
    List<JobItemResult> Results
);

public sealed record JobListResponse(List<JobResponse> Jobs);

/// <summary>Everything a client shows, sent first on every event connection.</summary>
public sealed record SnapshotEvent(
    DaemonStatusResponse Status,
    List<RepoResponse> Repos,
    SharedSettingsResponse Settings,
    List<LocalApp> LocalApps,
    List<JobResponse> Jobs
);

public static class EventNames
{
    public const string Snapshot = "snapshot";
    /// <summary>The whole list, after repositories were added, removed or moved.</summary>
    public const string Repos = "repos";
    public const string Repo = "repo";
    public const string Settings = "settings";
    public const string LocalApps = "localApps";
    public const string Job = "job";
    public const string Status = "status";
}

/// <param name="Mode">user or server.</param>
/// <param name="CrashReports">off, crashes or crashesAndLogs; null until the user has chosen.</param>
/// <param name="KeyringLocked">Saved access tokens cannot be read until the keyring is unlocked.</param>
/// <param name="ClosingForUpdate">An installer waits to replace GitHub Downloader itself; every client must end.</param>
public sealed record DaemonStatusResponse(
    string Version,
    string Mode,
    int ProcessId,
    DateTime StartedAt,
    WebAccessResponse Web,
    string? CrashReports,
    bool KeyringLocked,
    bool ClosingForUpdate = false
);

/// <param name="Available">Whether this installation can offer the web UI; Reason says why not.</param>
/// <param name="Access">local or network.</param>
/// <param name="Addresses">Where the web UI can be opened; empty while it is off.</param>
/// <param name="Error">Why the web UI is not reachable although it is on, such as a port in use.</param>
public sealed record WebAccessResponse(
    bool Available,
    string? Reason,
    bool Enabled,
    int Port,
    string Access,
    List<string> Addresses,
    string? Error
);

/// <summary>Changes only the given values.</summary>
public sealed record UpdateWebAccessRequest(bool? Enabled = null, int? Port = null, string? Access = null);

/// <param name="LocalInstallerVersionsToKeep">-1 keeps all.</param>
/// <param name="LogsToKeep">-1 keeps all.</param>
public sealed record SharedSettingsResponse(
    bool AutoCheckForUpdates,
    int CheckForUpdatesInterval,
    string GlobalDownloadPath,
    string DefaultAssetRule,
    int LocalInstallerVersionsToKeep,
    int LogsToKeep
);

/// <summary>Changes only the given values.</summary>
public sealed record UpdateSharedSettingsRequest(
    bool? AutoCheckForUpdates = null,
    int? CheckForUpdatesInterval = null,
    string? GlobalDownloadPath = null,
    string? DefaultAssetRule = null,
    int? LocalInstallerVersionsToKeep = null,
    int? LogsToKeep = null
);

public sealed record ReorderReposRequest([Required] List<string> RepoUrls);

/// <summary>Changes only the given values.</summary>
public sealed record UpdateLocalAppRequest(
    string? DesktopEntryArguments = null,
    string? DesktopEntryName = null,
    string? IconPath = null
);

/// <param name="JobId">The job that wrote the entry, or null.</param>
public sealed record LogEntryResponse(DateTime Time, string Level, string? JobId, string Text);

/// <param name="Entries">Oldest first.</param>
public sealed record LogResponse(List<LogEntryResponse> Entries);

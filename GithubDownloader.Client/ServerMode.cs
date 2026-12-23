using GithubDownloader.Core.Configuration;

namespace GithubDownloader.Client;

/// <summary>The choice between a daemon for each user and one for the whole computer, made with "ghd daemon mode".</summary>
public static class ServerMode
{
    public const string ServerUnit = "github-downloader-server.service";
    public const string UserUnit = "github-downloader.service";

    /// <summary>systemd creates this link when the server's unit is enabled; everyone can see it.</summary>
    internal static string EnabledLink { get; set; } = "/etc/systemd/system/multi-user.target.wants/" + ServerUnit;

    /// <summary>For tests, which always use a separate data folder.</summary>
    internal static bool? Override { get; set; }

    /// <summary>A separate data folder always has a daemon of its own.</summary>
    public static bool IsEnabled => Override ?? OperatingSystem.IsLinux() && !FileManager.HasCustomDataPath && IsUnitEnabled;

    // A link counts even if its target is missing.
    internal static bool IsUnitEnabled => new FileInfo(EnabledLink).LinkTarget is not null || File.Exists(EnabledLink);
}

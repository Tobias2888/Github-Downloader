using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Daemon.Hosting;

namespace GithubDownloader.Daemon.Services;

/// <summary>What the daemon tells clients about itself.</summary>
public sealed class DaemonState
{
    private readonly DaemonOptions _options;
    private readonly WebAccess _web;
    private readonly DateTime _startedAt = DateTime.UtcNow;

    public DaemonState(DaemonOptions options, WebAccess web)
    {
        _options = options;
        _web = web;
        web.Changed += NotifyChanged;
        BackgroundKeyringAccessTokenStore.LockedChanged += NotifyChanged;
    }

    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    public DaemonStatusResponse GetStatus() => new(AppInfo.Version, _options.ModeName, Environment.ProcessId, _startedAt,
        _web.ToResponse(), LevelName(CrashReporting.Settings.Level), BackgroundKeyringAccessTokenStore.IsLocked);

    public static string? LevelName(DiagnosticsLevel? level) => level switch
    {
        DiagnosticsLevel.Off => "off",
        DiagnosticsLevel.Crashes => "crashes",
        DiagnosticsLevel.CrashesAndLogs => "crashesAndLogs",
        _ => null
    };
}

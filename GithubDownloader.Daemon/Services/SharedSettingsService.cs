using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.LocalApplications;
using LoggerLib;

namespace GithubDownloader.Daemon.Services;

/// <summary>The settings all interfaces share. Changes apply per value, so two clients never undo each other's changes.</summary>
public sealed class SharedSettingsService
{
    private readonly object _lock = new();
    private readonly JobQueue _queue;
    private SharedSettings _settings;

    public SharedSettingsService(SharedSettings settings, JobQueue queue)
    {
        _settings = settings;
        _queue = queue;
    }

    /// <summary>Raised after settings changed, never while they are locked.</summary>
    public event Action? Changed;

    public SharedSettingsResponse ToResponse()
    {
        lock (_lock)
            return new SharedSettingsResponse(_settings.AutoCheckForUpdates, _settings.CheckForUpdatesInterval,
                _settings.GlobalDownloadPath, _settings.DefaultAssetRule, _settings.LocalInstallerVersionsToKeep ?? -1, _settings.LogsToKeep);
    }

    /// <exception cref="ArgumentException">A value is not valid; nothing was changed.</exception>
    /// <exception cref="BusyException">Saved installers cannot be deleted while a job may use them.</exception>
    public SharedSettingsResponse Update(UpdateSharedSettingsRequest request)
    {
        if (request.CheckForUpdatesInterval is <= 0) throw new ArgumentException("The update interval must be at least one minute.");
        if (request.LocalInstallerVersionsToKeep is < -1) throw new ArgumentException("The number of saved installers cannot be negative.");
        if (request.LogsToKeep is < -1 or 0) throw new ArgumentException("Keep at least one log file.");
        if (request.GlobalDownloadPath is not null && !Path.IsPathFullyQualified(request.GlobalDownloadPath))
            throw new ArgumentException("The download folder must be a full path.");
        if (request.LocalInstallerVersionsToKeep is not null && !_queue.IsIdle) throw new BusyException();

        List<string> changes = [];
        lock (_lock)
        {
            if (request.AutoCheckForUpdates is bool autoCheck) { _settings.AutoCheckForUpdates = autoCheck; changes.Add("automatic update checks"); }
            if (request.CheckForUpdatesInterval is int interval) { _settings.CheckForUpdatesInterval = interval; changes.Add("update interval"); }
            if (request.GlobalDownloadPath is string path) { _settings.GlobalDownloadPath = path; changes.Add("download folder"); }
            if (request.DefaultAssetRule is string rule) { _settings.DefaultAssetRule = rule; changes.Add("default asset rule"); }
            if (request.LocalInstallerVersionsToKeep is int versions) { _settings.LocalInstallerVersionsToKeep = versions == -1 ? null : versions; changes.Add("saved installers"); }
            if (request.LogsToKeep is int logs) { _settings.LogsToKeep = logs; changes.Add("log files"); }
            if (changes.Count > 0) _settings.Save();
        }
        if (changes.Count == 0) return ToResponse();

        _ = Logger.LogI($"Settings changed: {string.Join(", ", changes)}");
        Logger.KeepLogs = ToResponse().LogsToKeep;
        Changed?.Invoke();
        if (request.LocalInstallerVersionsToKeep is int limit) LocalApps.Store.ApplyInstallerRetention(limit == -1 ? null : limit);
        return ToResponse();
    }

    /// <summary>Reads the settings again after an import replaced their file.</summary>
    public void Reload()
    {
        SharedSettings settings = SharedSettings.Load();
        lock (_lock) _settings = settings;
        Logger.KeepLogs = settings.LogsToKeep;
        Changed?.Invoke();
    }
}

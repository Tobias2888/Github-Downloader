using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.ComponentModel;
using GithubDownloader.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Desktop.Models;
using GithubDownloader.Desktop.Services;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using LoggerLib;

namespace GithubDownloader.Desktop.ViewModels;

public class SettingsViewModel : ViewModelBase
{
    private readonly App _app = (App)Application.Current!;
    private int _localInstallerRetentionMode;
    private int _localInstallerVersionsToKeep;
    private string _localInstallerRetentionStatus = "";
    private bool _showLocalInstallerRetentionConfirmation;
    private bool _showNetworkAccessConfirmation;
    private int? _webPort;
    private bool? _requestedWebEnabled;

    // An import replaces the whole object.
    private AppSettings Settings => _app.MainViewModel.AppSettings;
    private DaemonSession Session => _app.Session;

    public SettingsViewModel() => ReadLocalInstallerRetention();

    /// <summary>Shows changes made elsewhere while the page is open.</summary>
    public void Attach()
    {
        Session.SettingsChanged += OnSettingsChanged;
        Session.StatusChanged += OnStatusChanged;
        _app.MainViewModel.PropertyChanged += OnMainViewModelChanged;
        OnPropertyChanged(string.Empty);
    }

    public void Detach()
    {
        Session.SettingsChanged -= OnSettingsChanged;
        Session.StatusChanged -= OnStatusChanged;
        _app.MainViewModel.PropertyChanged -= OnMainViewModelChanged;
    }

    private void OnMainViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.AppSettings)) OnSettingsChanged();
    }

    private int? _shownRetention;

    private void OnSettingsChanged()
    {
        // A draft that was not saved yet stays, unless the saved limit itself changed.
        if (Settings.Shared.LocalInstallerVersionsToKeep != _shownRetention)
        {
            ReadLocalInstallerRetention();
            ShowLocalInstallerRetentionConfirmation = false;
        }
        OnPropertyChanged(string.Empty);
    }

    private void OnStatusChanged()
    {
        _crashReportsStatus = null;
        OnPropertyChanged(string.Empty);
    }

    private void ReadLocalInstallerRetention()
    {
        _shownRetention = Settings.Shared.LocalInstallerVersionsToKeep;
        _localInstallerRetentionMode = _shownRetention.HasValue ? 0 : 1;
        _localInstallerVersionsToKeep = _shownRetention ?? LocalInstallerRetention.DefaultVersionsToKeep;
    }

    public int LocalInstallerRetentionMode
    {
        get => _localInstallerRetentionMode;
        set
        {
            if (value is < 0 or > 1 || value == _localInstallerRetentionMode) return;
            _localInstallerRetentionMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LimitLocalInstallerVersions));
            OnPropertyChanged(nameof(IsReducingLocalInstallerRetention));
            ShowLocalInstallerRetentionConfirmation = false;
            LocalInstallerRetentionStatus = "";
        }
    }

    public bool LimitLocalInstallerVersions => LocalInstallerRetentionMode == 0;

    public int LocalInstallerVersionsToKeep
    {
        get => _localInstallerVersionsToKeep;
        set
        {
            if (value < 0 || value == _localInstallerVersionsToKeep) return;
            _localInstallerVersionsToKeep = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsReducingLocalInstallerRetention));
            ShowLocalInstallerRetentionConfirmation = false;
            LocalInstallerRetentionStatus = "";
        }
    }

    public string LocalInstallerRetentionStatus
    {
        get => _localInstallerRetentionStatus;
        private set { _localInstallerRetentionStatus = value; OnPropertyChanged(); }
    }

    public bool IsReducingLocalInstallerRetention => LimitLocalInstallerVersions
        && (!Settings.Shared.LocalInstallerVersionsToKeep.HasValue || LocalInstallerVersionsToKeep < Settings.Shared.LocalInstallerVersionsToKeep.Value);

    public bool ShowLocalInstallerRetentionConfirmation
    {
        get => _showLocalInstallerRetentionConfirmation;
        private set { _showLocalInstallerRetentionConfirmation = value; OnPropertyChanged(); }
    }

    public void CancelLocalInstallerRetention() => ShowLocalInstallerRetentionConfirmation = false;

    public void ConfirmLocalInstallerRetention()
    {
        if (ShowLocalInstallerRetentionConfirmation) _ = SaveLocalInstallerRetentionAsync(confirmed: true);
    }

    public void SaveLocalInstallerRetention() => _ = SaveLocalInstallerRetentionAsync(confirmed: false);

    private async Task SaveLocalInstallerRetentionAsync(bool confirmed)
    {
        if (IsReducingLocalInstallerRetention && !confirmed)
        {
            ShowLocalInstallerRetentionConfirmation = true;
            return;
        }
        ShowLocalInstallerRetentionConfirmation = false;
        try
        {
            // The daemon also deletes the saved installers beyond the limit.
            await Session.UpdateSettingsAsync(new UpdateSharedSettingsRequest(LocalInstallerVersionsToKeep: LimitLocalInstallerVersions ? LocalInstallerVersionsToKeep : -1));
            _shownRetention = Settings.Shared.LocalInstallerVersionsToKeep;
            OnPropertyChanged(nameof(IsReducingLocalInstallerRetention));
            LocalInstallerRetentionStatus = "Saved. The limit applies to existing and future installers.";
        }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            LocalInstallerRetentionStatus = $"The limit was not applied: {exception.Message}";
        }
    }

    // Web access

    private WebAccessResponse? Web => Session.Status?.Web;

    /// <summary>Only the Linux packages can offer the web UI.</summary>
    public bool IsWebAvailable => Web?.Available == true;

    public bool WebEnabled
    {
        get => _requestedWebEnabled ?? Web?.Enabled == true;
        set
        {
            if (value == WebEnabled) return;
            // Shown until the daemon answers. If it refuses, the switch only moves back because this value changes back.
            _requestedWebEnabled = value;
            OnPropertyChanged();
            _ = ChangeWebAccessAsync(new UpdateWebAccessRequest(Enabled: value));
        }
    }

    /// <summary>The port as typed; applied with <see cref="SaveWebPort"/>.</summary>
    public int WebPort
    {
        get => _webPort ?? Web?.Port ?? 2008;
        set { _webPort = value; OnPropertyChanged(); }
    }

    public void SaveWebPort() => _ = ChangeWebAccessAsync(new UpdateWebAccessRequest(Port: WebPort));

    /// <summary>0: this computer only, 1: the whole network.</summary>
    public int WebAccessIndex
    {
        get => ShowNetworkAccessConfirmation || Web?.Access == "network" ? 1 : 0;
        set
        {
            if (value is < 0 or > 1 || value == WebAccessIndex) return;
            if (value == 1) ShowNetworkAccessConfirmation = true;
            else if (ShowNetworkAccessConfirmation) ShowNetworkAccessConfirmation = false;
            else _ = ChangeWebAccessAsync(new UpdateWebAccessRequest(Access: "local"));
        }
    }

    public bool ShowNetworkAccessConfirmation
    {
        get => _showNetworkAccessConfirmation;
        private set
        {
            _showNetworkAccessConfirmation = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(WebAccessIndex));
        }
    }

    public void ConfirmNetworkAccess()
    {
        ShowNetworkAccessConfirmation = false;
        _ = ChangeWebAccessAsync(new UpdateWebAccessRequest(Access: "network"));
    }

    public void CancelNetworkAccess() => ShowNetworkAccessConfirmation = false;

    public string WebAddresses => Web is not { Addresses.Count: > 0 } web ? "" : "Open in a browser: " + string.Join(", ", web.Addresses);

    public string WebStatus => _webStatus ?? Web?.Error ?? "";
    private string? _webStatus;

    private async Task ChangeWebAccessAsync(UpdateWebAccessRequest change)
    {
        _webStatus = null;
        try
        {
            await Session.UpdateWebAccessAsync(change);
            if (change.Port is not null) _webPort = null;
        }
        catch (Exception exception) when (DaemonSession.IsExpected(exception)) { _webStatus = exception.Message; }
        // After a refusal the controls go back to what applies.
        if (change.Enabled is not null) _requestedWebEnabled = null;
        OnPropertyChanged(string.Empty);
    }

    // Logs

    /// <summary>Holds a folder for each program: daemon, desktop and cli.</summary>
    public string LogsFolder => Path.Combine(FileManager.AppdataPath, "logs");

    public bool LimitSavedLogs
    {
        get => Settings.Shared.LogsToKeep != -1;
        set
        {
            if (LimitSavedLogs == value) return;
            SaveLogRetention(value ? 30 : -1);
            OnPropertyChanged();
            OnPropertyChanged(nameof(LogsToKeep));
        }
    }

    public int LogsToKeep
    {
        get => LimitSavedLogs ? Settings.Shared.LogsToKeep : 30;
        set
        {
            if (value < 1 || !LimitSavedLogs || Settings.Shared.LogsToKeep == value) return;
            SaveLogRetention(value);
            OnPropertyChanged();
        }
    }

    private void SaveLogRetention(int logs)
    {
        Session.ChangeSettings(new UpdateSharedSettingsRequest(LogsToKeep: logs));
        Logger.KeepLogs = logs;
        _ = Logger.LogI("Setting changed: LogsToKeep");
    }

    public string LogsStatus
    {
        get => _logsStatus;
        private set { _logsStatus = value; OnPropertyChanged(); }
    }
    private string _logsStatus = "";

    public async Task OpenLogsFolder(Visual visual)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(visual);
        if (topLevel is null) return;
        try
        {
            DirectoryInfo directory = Directory.CreateDirectory(LogsFolder);
            bool opened = await topLevel.Launcher.LaunchDirectoryInfoAsync(directory);
            LogsStatus = opened ? "" : "Could not open the logs folder with your file manager.";
            if (!opened) _ = Logger.LogW("Could not open logs folder");
        }
        catch (Exception exception)
        {
            LogsStatus = "Could not open the logs folder. Check folder access and your file manager.";
            _ = Logger.LogE($"Could not open logs folder ({exception.GetType().Name})");
        }
    }

    /// <summary>0: send nothing, 1: crash reports only, 2: crash reports and logs. Applies right away.</summary>
    public int CrashReportsLevel
    {
        get => (int)(CrashReporting.LoadLevel() ?? DiagnosticsLevel.Off);
        set
        {
            if (value is < 0 or > 2 || CrashReportsLevel == value && CrashReporting.LoadLevel() is not null) return;
            try
            {
                CrashReporting.SetLevel((DiagnosticsLevel)value);
                _ = _app.SendCrashReportsChoiceAsync();
                CrashReportsStatus = CrashReporting.Describe(DiagnosticsSettings.Load());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                CrashReportsStatus = "Could not save this setting. Check access to the app data folder.";
                _ = Logger.LogE($"Saving crash reporting choice failed ({exception.GetType().Name})");
            }
            OnPropertyChanged();
        }
    }

    /// <summary>The address of the user's own Crashdesk server as typed; saved with <see cref="SaveCrashReportsServer"/>.</summary>
    public string CrashReportsServer
    {
        get => _crashReportsServer ??= DiagnosticsSettings.Load().CustomServer ?? "";
        set { _crashReportsServer = value; OnPropertyChanged(); }
    }
    private string? _crashReportsServer;

    public void SaveCrashReportsServer()
    {
        try
        {
            CrashReporting.Save(CrashReporting.LoadLevel() ?? DiagnosticsLevel.Off, CrashReportsServer);
            _ = _app.SendCrashReportsChoiceAsync();
            _crashReportsServer = null;
            OnPropertyChanged(nameof(CrashReportsServer));
            CrashReportsStatus = CrashReporting.Describe(DiagnosticsSettings.Load());
        }
        catch (ArgumentException exception)
        {
            CrashReportsStatus = exception.Message;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CrashReportsStatus = "Could not save this setting. Check access to the app data folder.";
            _ = Logger.LogE($"Saving crash reporting server failed ({exception.GetType().Name})");
        }
    }

    public string CrashReportsDetails => CrashReporting.ConsentDetails;

    public Uri PrivacyNotice { get; } = new(CrashReporting.PrivacyNotice);

    /// <summary>Needed to ask for the deletion of logs.</summary>
    public string? InstallationId => CrashReporting.SavedInstallId is string id ? $"Installation ID (logs carry it): {id}" : null;

    public string CrashReportsStatus
    {
        get => _crashReportsStatus ??= CrashReporting.Describe(DiagnosticsSettings.Load());
        private set { _crashReportsStatus = value; OnPropertyChanged(); OnPropertyChanged(nameof(InstallationId)); }
    }
    private string? _crashReportsStatus;

    public WindowState WindowState
    {
        get => Settings.WindowState;
        set
        {
            if (Settings.WindowState == value) return;
            _ = Logger.LogI("Setting changed: WindowState");
            Settings.WindowState = value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public bool NotificationsEnabled
    {
        get => Settings.Notifications.Enabled;
        set
        {
            if (Settings.Notifications.Enabled == value) return;
            _ = Logger.LogI("Setting changed: NotificationsEnabled");
            Settings.Notifications.Enabled = value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public bool NotifyUpdatesAvailable
    {
        get => Settings.Notifications.UpdatesAvailable;
        set
        {
            if (Settings.Notifications.UpdatesAvailable == value) return;
            _ = Logger.LogI("Setting changed: NotifyUpdatesAvailable");
            Settings.Notifications.UpdatesAvailable = value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public int UpdateNotificationMode
    {
        get => Settings.Notifications.RepeatUpdateNotifications ? 1 : 0;
        set
        {
            if (value is < 0 or > 1 || UpdateNotificationMode == value) return;
            Settings.Notifications.RepeatUpdateNotifications = value == 1;
            _ = Logger.LogI("Setting changed: UpdateNotificationMode");
            OnPropertyChanged();
            OnPropertyChanged(nameof(RepeatUpdateNotifications));
            Settings.Save();
        }
    }

    public bool RepeatUpdateNotifications => Settings.Notifications.RepeatUpdateNotifications;

    public int UpdateReminderIntervalMinutes
    {
        get => Settings.Notifications.UpdateReminderIntervalMinutes;
        set
        {
            if (UpdateReminderIntervalMinutes == value) return;
            Settings.Notifications.UpdateReminderIntervalMinutes = value;
            _ = Logger.LogI("Setting changed: UpdateReminderIntervalMinutes");
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public bool NotifyDownloadsCompleted
    {
        get => Settings.Notifications.DownloadsCompleted;
        set
        {
            if (Settings.Notifications.DownloadsCompleted == value) return;
            _ = Logger.LogI("Setting changed: NotifyDownloadsCompleted");
            Settings.Notifications.DownloadsCompleted = value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public bool NotifyKdeProgress
    {
        get => Settings.Notifications.KdeProgress;
        set
        {
            if (Settings.Notifications.KdeProgress == value) return;
            _ = Logger.LogI("Setting changed: NotifyKdeProgress");
            Settings.Notifications.KdeProgress = value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public bool LimitNotificationTimes
    {
        get => Settings.Notifications.LimitToTimeWindow;
        set
        {
            if (Settings.Notifications.LimitToTimeWindow == value) return;
            _ = Logger.LogI("Setting changed: LimitNotificationTimes");
            Settings.Notifications.LimitToTimeWindow = value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public TimeSpan? NotificationStartTime
    {
        get => Settings.Notifications.StartTime;
        set
        {
            if (!value.HasValue) return;
            if (Settings.Notifications.StartTime == value.Value) return;
            _ = Logger.LogI("Setting changed: NotificationStartTime");
            Settings.Notifications.StartTime = value.Value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public TimeSpan? NotificationEndTime
    {
        get => Settings.Notifications.EndTime;
        set
        {
            if (!value.HasValue) return;
            if (Settings.Notifications.EndTime == value.Value) return;
            _ = Logger.LogI("Setting changed: NotificationEndTime");
            Settings.Notifications.EndTime = value.Value;
            OnPropertyChanged();
            Settings.Save();
        }
    }

    public bool AutoCheckForUpdates
    {
        get => Settings.Shared.AutoCheckForUpdates;
        set
        {
            if (Settings.Shared.AutoCheckForUpdates == value) return;
            _ = Logger.LogI("Setting changed: AutoCheckForUpdates");
            Session.ChangeSettings(new UpdateSharedSettingsRequest(AutoCheckForUpdates: value));
            OnPropertyChanged();
        }
    }

    public int CheckForUpdatesInterval
    {
        get => Settings.Shared.CheckForUpdatesInterval;
        set
        {
            if (value < 1 || Settings.Shared.CheckForUpdatesInterval == value) return;
            _ = Logger.LogI("Setting changed: CheckForUpdatesInterval");
            Session.ChangeSettings(new UpdateSharedSettingsRequest(CheckForUpdatesInterval: value));
            OnPropertyChanged();
        }
    }

    public string GlobalDownloadPath
    {
        get => Settings.Shared.GlobalDownloadPath;
        set
        {
            if (Settings.Shared.GlobalDownloadPath == value) return;
            _ = Logger.LogI("Setting changed: GlobalDownloadPath");
            Session.ChangeSettings(new UpdateSharedSettingsRequest(GlobalDownloadPath: value));
            OnPropertyChanged();
        }
    }

    public string DefaultAssetRule
    {
        get => Settings.Shared.DefaultAssetRule;
        set
        {
            string rule = value ?? "";
            if (Settings.Shared.DefaultAssetRule == rule) return;
            _ = Logger.LogI("Setting changed: DefaultAssetRule");
            Session.ChangeSettings(new UpdateSharedSettingsRequest(DefaultAssetRule: rule));
            OnPropertyChanged();
        }
    }

    public void SetWindowState(WindowState state)
    {
        WindowState = state;
    }

    public async Task BrowseDownloadPath(Visual visual)
    {
        _ = Logger.LogI("Download folder selection requested");
        TopLevel? topLevel = TopLevel.GetTopLevel(visual);
        if (topLevel is null) return;

        IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "Select Download Folder",
                AllowMultiple = false
            });

        if (folders.Count == 0) _ = Logger.LogI("Download folder selection cancelled");
        if (folders.Count > 0)
        {
            GlobalDownloadPath = folders[0].Path.LocalPath;
        }
    }

    private string _configurationStatus = "";
    public string ConfigurationStatus
    {
        get => _configurationStatus;
        private set { _configurationStatus = value; OnPropertyChanged(); }
    }

    private static readonly FilePickerFileType[] ArchiveFileTypes =
    [
        new("ZIP archive") { Patterns = ["*.zip"] },
        new("Gzip compressed TAR archive") { Patterns = ["*.tar.gz"] }
    ];

    public async Task ExportConfig(Visual visual)
    {
        _ = Logger.LogI("Configuration export requested");
        if (TopLevel.GetTopLevel(visual) is not Window owner) return;
        ConfigurationStatus = "";
        InstallerExportMode? mode = await new ExportConfigurationDialog().ShowDialog<InstallerExportMode?>(owner);
        if (mode is null) return;
        try
        {
            IStorageFile? file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Configuration",
                SuggestedFileName = "github-downloader-config.zip",
                DefaultExtension = "zip",
                ShowOverwritePrompt = true,
                FileTypeChoices = ArchiveFileTypes
            });
            if (file is null) return;
            Settings.Save();
            await Session.SaveChangesAsync();
            await Session.Client.ExportAsync(new ExportConfigRequest(file.Path.LocalPath, mode.Value.ToString().ToLowerInvariant()));
            ConfigurationStatus = "Configuration exported.";
            _ = Logger.LogI("Configuration export completed");
        }
        catch (Exception exception)
        {
            ConfigurationStatus = $"Export failed: {exception.Message}";
            _ = Logger.LogE($"Configuration export failed ({exception.GetType().Name})");
        }
    }

    public async Task ImportConfig(Visual visual)
    {
        _ = Logger.LogI("Configuration import requested");
        TopLevel? topLevel = TopLevel.GetTopLevel(visual);
        if (topLevel is null) return;
        ConfigurationStatus = "";
        try
        {
            IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Configuration",
                AllowMultiple = false,
                FileTypeFilter = [new("Configuration files") { Patterns = ["*.zip", "*.tar.gz", "*.json"] }]
            });
            if (files.Count == 0) return;
            await Session.SaveChangesAsync();
            // The repositories, settings and local apps arrive as events, like changes by any other client.
            await Session.Client.ImportAsync(files[0].Path.LocalPath);
            ConfigurationStatus = "Configuration imported.";
            _ = Logger.LogI("Configuration import completed");
        }
        catch (Exception exception)
        {
            ConfigurationStatus = $"Import failed: {exception.Message}";
            _ = Logger.LogE($"Configuration import failed ({exception.GetType().Name})");
        }
    }
}

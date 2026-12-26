using GithubDownloader.Core.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using GithubDownloader.Client;
using GithubDownloader.Core;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Notifications;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.Models;
using GithubDownloader.Desktop.Services;
using GithubDownloader.Desktop.ViewModels;
using LoggerLib;
using SecretsLib;

namespace GithubDownloader.Desktop;

public partial class App : Application
{
    public MainViewModel MainViewModel { get; } = new();
    public DownloadStatusViewModel DownloadStatusViewModel { get; } = new();
    public HomeViewModel HomeViewModel { get; } = new();
    public RepoDetailsViewModel RepoDetailsViewModel { get; } = new();

    /// <summary>The connection to the daemon, which does all the work.</summary>
    public DaemonSession Session { get; }

    /// <summary>Asks which of the extracted files starts an app.</summary>
    internal Func<string, IReadOnlyList<string>, Task<string?>> SelectExecutable { get; set; }
    
    /// <summary>Null while the app is only in the tray: a hidden window would keep all of its memory.</summary>
    public MainWindow? MainWindow;
    private WindowPlacement? _lastPlacement;
    private TrayIcon _trayIcon = new();
    private readonly DispatcherTimer _notificationTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    public NotificationService Notifications { get; }

    public App()
    {
        Notifications = new(() => MainViewModel.AppSettings.Notifications,
            message => DesktopNotificationSender.SendAsync(message, ShowMainWindow));
        SelectExecutable = SelectArchiveExecutableAsync;
        Session = new DaemonSession(() => MainViewModel.AppSettings.Shared);
        Session.ReposChanged += Session_OnReposChanged;
        Session.SettingsChanged += () => Logger.KeepLogs = MainViewModel.AppSettings.Shared.LogsToKeep;
        Session.StatusChanged += Session_OnStatusChanged;
        Session.ConnectionChanged += () =>
        {
            MainViewModel.ConnectionProblem = Session.Problem;
            MainViewModel.IsServerMode = Session.IsServerMode;
            MainViewModel.IsConnecting = Session.IsConnecting;
        };
        Session.JobChanged += Session_OnJobChanged;
        Session.SaveFailed += ShowProblem;
        DownloadStatusViewModel.CancelRequested += id => _ = CancelJobAsync(id);
        DownloadStatusViewModel.LogRequested += ShowDaemonLog;
    }

    /// <summary>Shows what went wrong in the main window.</summary>
    internal void ShowProblem(string message)
    {
        _ = Logger.LogW(message);
        MainViewModel.Notice = message;
    }

    private void Session_OnReposChanged()
    {
        UpdateIcon();
        if (MainViewModel.CurrentPage is RepoDetailsViewModel && RepoDetailsViewModel.Repo is Repo repo && !Session.Repos.Contains(repo))
            MainViewModel.SwitchPage(ViewNames.Home);
    }

    private void Session_OnStatusChanged()
    {
        if (Session.Status is not { } status) return;
        // Another interface changed the choice.
        if (status.CrashReports != CrashReporting.LevelName(CrashReporting.Settings.Level)) CrashReporting.Reload();
        if (status.ClosingForUpdate) ShutdownForSelfUpdate();
    }

    private readonly HashSet<string> _askedPrompts = [];

    private void Session_OnJobChanged(JobResponse job)
    {
        DownloadStatusViewModel.Update(Session.Jobs, job);
        if (job.Prompt is { Kind: "executable" } prompt && _askedPrompts.Add(prompt.Id)) _ = AnswerAsync(job, prompt);
        if (DaemonSession.IsOpen(job)) return;
        if (job.Kind == JobKinds.Search) _ = Notifications.NotifyUpdatesAvailableAsync(Session.Repos);
        // The import also replaced this app's own settings.
        if (job is { Kind: JobKinds.Import, State: JobStates.Succeeded }) MainViewModel.AppSettings = AppSettings.Load();
    }

    private async Task AnswerAsync(JobResponse job, JobPromptResponse prompt)
    {
        string? path = await SelectExecutable(prompt.Text, prompt.Choices);
        await TryAsync(() => Session.Client.AnswerJobAsync(job.Id, prompt.Id, path));
    }

    private async Task CancelJobAsync(string id)
    {
        if (!await TryAsync(() => Session.Client.CancelJobAsync(id))) DownloadStatusViewModel.CancelFailed(id);
    }

    /// <summary>Runs a request to the daemon; if it fails, shows why and returns false.</summary>
    internal async Task<bool> TryAsync(Func<Task> request)
    {
        try
        {
            await request();
            return true;
        }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            ShowProblem(exception.Message);
            return false;
        }
    }

    internal void ShowDaemonLog(string? job)
    {
        Views.DaemonLogsWindow window = new(Session, job);
        if (MainWindow is { IsVisible: true }) window.Show(MainWindow);
        else window.Show();
    }

    internal void ShutdownForSelfUpdate()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Self-updates require the desktop application.");
        _notificationTimer.Stop();
        _trayIcon.IsVisible = false;
        desktop.Shutdown();
    }

    public void ShowMainWindow()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ShowMainWindow);
            return;
        }

        if (MainWindow is null)
        {
            MainWindow = new(_lastPlacement);
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.MainWindow = MainWindow;
        }
        if (MainWindow.WindowState == WindowState.Minimized)
            MainWindow.WindowState = WindowState.Normal;
        _ = Logger.LogI("Showing main window");
        MainWindow.Show();
        MainWindow.Activate();
        _ = AskForCrashReportingConsentAsync(MainWindow);
    }

    /// <summary>Called when the main window was closed to the tray.</summary>
    internal void MainWindowClosed(MainWindow window, WindowPlacement placement)
    {
        if (MainWindow != window) return;
        _ = Logger.LogI("Main window closed to tray");
        MainWindow = null;
        _lastPlacement = placement;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = null;
        MainViewModel.SwitchPage(ViewNames.Home);
        _ = ReleaseMemoryInTrayAsync();
    }

    private static readonly TimeSpan MemoryReleaseDelay = TimeSpan.FromSeconds(2);

    /// <summary>Releases what the window needed, unless it is opened again right away.</summary>
    private async Task ReleaseMemoryInTrayAsync()
    {
        await Task.Delay(MemoryReleaseDelay);
        if (MainWindow is null) await MemoryRelease.RunAsync();
    }

    private bool _askingCrashReportingConsent;

    /// <summary>Asks once, the first time the window is shown, what may be sent to Crashdesk.</summary>
    private async Task AskForCrashReportingConsentAsync(Window owner)
    {
        if (_askingCrashReportingConsent || CrashReporting.LoadLevel() is not null) return;
        _askingCrashReportingConsent = true;
        try
        {
            DiagnosticsLevel? level = await new Views.CrashReportingConsentDialog().ShowDialog<DiagnosticsLevel?>(owner);
            // Closing the dialog without choosing asks again at the next start.
            if (level is null) return;
            CrashReporting.SetLevel(level.Value);
            await SendCrashReportsChoiceAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogE($"Saving crash reporting consent failed ({exception.GetType().Name})");
        }
        finally
        {
            _askingCrashReportingConsent = false;
        }
    }

    /// <summary>Tells the running daemon about the saved choice; a daemon that starts later reads it itself.</summary>
    internal async Task SendCrashReportsChoiceAsync()
    {
        DiagnosticsSettings diagnostics = DiagnosticsSettings.Load();
        if (Session.Status is null || CrashReporting.LevelName(diagnostics.Level) is not string level) return;
        await TryAsync(() => Session.Client.SetCrashReportsAsync(new SetCrashReportsRequest(level, diagnostics.CustomServer)));
    }

    /// <summary>
    /// Runs a job in the daemon, shows its progress and reports the result. Returns whether it succeeded. The job
    /// goes on if this app is closed.
    /// </summary>
    public async Task<bool> RunJobAsync(StartJobRequest request, bool showNotification = true)
    {
        KdeOperationNotification? notification = null;
        long reported = 0;
        void Report(JobResponse state)
        {
            if (reported == 0)
            {
                // A short job can be over before the answer to its request arrives.
                if (state.State != JobStates.Succeeded) DownloadStatusViewModel.Show();
                notification = KdeOperationNotification.Start(state.Title, () => Dispatcher.UIThread.Post(() => DownloadStatusViewModel.Cancel(state.Id)),
                    enabled: showNotification && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                        && MainViewModel.AppSettings.Notifications.KdeProgress && MainViewModel.AppSettings.Notifications.AllowsNotifications(DateTime.Now));
            }
            notification?.SetRepository(state.Progress.CurrentItem);
            OperationLogEntry? last = state.Progress.Logs.LastOrDefault(entry => entry.Sequence > reported);
            if (state.Progress.Transfer is not null) notification?.ReportTransfer(state.Progress.Transfer);
            else if (last is not null || state.Progress.Status.Length > 0) notification?.ReportStatus(last?.Message ?? state.Progress.Status);
            reported = Math.Max(1, last?.Sequence ?? reported);
        }

        JobResponse job;
        try { job = await Session.RunJobAsync(request, Report); }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            ShowProblem(exception.Message);
            return false;
        }

        bool succeeded = job.State == JobStates.Succeeded;
        bool reportedNatively = notification is not null && await notification.FinishAsync(succeeded, job.State == JobStates.Cancelled, job.Error);
        if (succeeded && !reportedNatively && job.Kind is JobKinds.Update or JobKinds.Reinstall)
        {
            JobItemResult[] updated = job.Results.Where(result => result.Status == HistoryStatus.Succeeded).ToArray();
            await Notifications.NotifyDownloadsCompletedAsync(updated.Length, updated.Length == 1 ? updated[0].Name : null);
        }
        return succeeded;
    }

    /// <summary>Installs the offered version; asks first if the user has marked it as skipped.</summary>
    public async Task<bool> UpdateRepoAsync(Repo repo, bool reinstall = false, bool checkForUpdates = false)
    {
        _ = Logger.LogI(reinstall ? "Repository reinstall requested" : "Repository update requested");
        bool skipped = repo.IsOfferedVersionSkipped;
        if (skipped && !await ConfirmSkippedVersionAsync(repo)) return false;
        // Another check could offer a version that the user was not asked about.
        return await RunJobAsync(new StartJobRequest(reinstall ? JobKinds.Reinstall : JobKinds.Update, [repo.Id],
            CheckFirst: checkForUpdates && !skipped, AllowSkipped: skipped));
    }

    private async Task<bool> ConfirmSkippedVersionAsync(Repo repo)
    {
        if (MainWindow is null) return false;
        string tag = repo.Tag;
        if (!await Views.ConfirmDialog.ShowAsync(MainWindow, $"{tag} is marked as skipped. Install it anyway?",
                $"This installs {tag} of {repo.Name}. The version stays on the list of skipped versions.", "Install anyway")) return false;
        if (repo.Tag == tag) return true;
        ShowProblem($"{repo.Name} offers another version now. Nothing was installed.");
        return false;
    }

    public async Task ReinstallAllReposAsync()
    {
        if (Session.Repos.Count == 0) return;
        _ = Logger.LogI("Reinstall all repositories confirmed");
        await RunJobAsync(new StartJobRequest(JobKinds.Reinstall, CheckFirst: true, SkipExcluded: false));
    }

    private Task<string?> SelectArchiveExecutableAsync(string directory, IReadOnlyList<string> candidates)
    {
        ShowMainWindow();
        return MainWindow is null ? Task.FromResult<string?>(null)
            : ArchiveExecutablePicker.SelectAsync(MainWindow, directory, candidates);
    }

    public async Task UninstallRepoAsync(Repo repo)
    {
        _ = Logger.LogI("Repository uninstall requested");
        if (!repo.CanUninstall || MainWindow is null)
        {
            _ = Logger.LogW("Repository uninstall unavailable");
            return;
        }
        Views.UninstallRepoDialog dialog = new(repo);
        string? package = await dialog.ShowDialog<string?>(MainWindow);
        if (package is null)
        {
            _ = Logger.LogI("Repository uninstall cancelled");
            return;
        }
        _ = Logger.LogI("Repository uninstall confirmed");
        await RunJobAsync(new StartJobRequest(JobKinds.Uninstall, [repo.Id], PackageName: package));
    }

    /// <summary>Closes the app. Running jobs belong to the daemon and go on.</summary>
    internal async Task QuitAsync()
    {
        await Logger.LogI("Application quit requested");
        try { await Session.SaveChangesAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { _ = Logger.LogW("Quitting without waiting longer for the last changes to be saved"); }

        // LoggerLib's exit handler blocks until pending log writes finish, and a write started on the UI thread
        // resumes on the UI thread. Exiting from the UI thread would deadlock, so exit from the thread pool and
        // keep the UI thread free to complete those writes.
        await Task.Run(() => Environment.Exit(0));
    }

    private const string ResPath = "avares://Github-Downloader/resources/";
    
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            Dispatcher.UIThread.UnhandledException += OnUIThreadUnhandledException;

            InitializeTrayIcon();
            StartApplication();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void OnUIThreadUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _ = Logger.LogE($"Unhandled UI exception: {e.Exception.GetType().Name}");
        CrashReporting.Capture(e.Exception);
        if (Application.Current is App app)
        {
            app.MainViewModel.SwitchPage(ViewNames.Home);
        }
        e.Handled = true;
    }

    // Framework initialization cannot await startup; observe failures at this lifecycle boundary.
    private async void StartApplication()
    {
        try { await Start(); }
        catch (Exception exception)
        {
            if (Logger.HasFileBeenCreated)
                await Logger.LogE($"Application startup failed ({exception.GetType().Name})");
            CrashReporting.Capture(exception);
        }
    }

    private async Task Start()
    {
        if (!SecretsManager.Initialized)
        {
            SecretsManager.Initialize("hofinga.gh-downloader.secret");
        }
        
        // A folder of its own, so that no other process's cleanup deletes the open file.
        Logger.LogDir = Path.Join(FileManager.AppdataPath, "logs", "desktop");
        Logger.LogToTerminal = true;
        Logger.LogFirstChance = true;
        Logger.LogDebug = false;
        Logger.LogLevel = LogLevel.Info;
        AppInfo.ConfigureLogHeader("desktop");
        // Retention must be configured before LoggerLib creates (and prunes) the session log.
        try
        {
            MainViewModel.AppSettings = AppSettings.Load(writeLogs: false);
        }
        catch (Exception exception)
        {
            await Logger.CreateFileAsync();
            await Logger.LogE($"Application settings load failed ({exception.GetType().Name})");
            throw;
        }
        Logger.KeepLogs = MainViewModel.AppSettings.Shared.LogsToKeep;
        await Logger.CreateFileAsync();
        _ = Logger.LogI("Application settings loaded");
        CrashReporting.Initialize("desktop");
        Session.Connect(new DaemonClient("desktop"));
        await InitializeAsync(Program.DesktopActivation, Session.Ready);

        _notificationTimer.Tick += async (_, _) => await Notifications.NotifyUpdatesAvailableAsync(Session.Repos);
        _notificationTimer.Start();
        // Started hidden: the start itself also leaves memory behind.
        await ReleaseMemoryInTrayAsync();
    }

    private static readonly TimeSpan ConnectionWait = TimeSpan.FromSeconds(2);

    /// <summary>Allows the window to open once the repositories are there, or without them if that takes long.</summary>
    internal async Task InitializeAsync(DesktopActivationService? activation, Task connected)
    {
        await Task.WhenAny(connected, Task.Delay(ConnectionWait));
        UpdateIcon();
        activation?.SetShowWindowHandler(ShowMainWindow);
    }

    /// <summary>Refreshes the "updates available" state shown by the tray icon.</summary>
    internal void UpdateIcon()
    {
        MainViewModel.HasUpdates = HasAvailableUpdates(Session.Repos);
    }

    internal static bool HasAvailableUpdates(IEnumerable<Repo> repositories) =>
        repositories.Any(repo => repo.HasUpdate);
    
    // Windows' taskbar is light by default, where the light icon alone cannot be seen; "tile" has a dark background.
    private static WindowIcon LoadTrayIcon(bool hasUpdates) => new(new Bitmap(AssetLoader.Open(new(Path.Join(ResPath,
        "icon" + (hasUpdates ? "_update" : "") + (OperatingSystem.IsWindows() ? "_tile" : "") + ".png")))));

    internal void InitializeTrayIcon()
    {
        _trayIcon = new()
        {
            IsVisible = true,
            ToolTipText = "Github Downloader",
            Icon = LoadTrayIcon(hasUpdates: false)
        };

        MainViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(MainViewModel.HasUpdates)) return;
            
            _trayIcon.Icon = LoadTrayIcon(MainViewModel.HasUpdates);
        };

        _trayIcon.Clicked += (_, _) =>
        {
            switch (MainWindow?.IsVisible)
            {
                case true: 
                    MainWindow.Close();
                    break;
                default: ShowMainWindow(); break;
            }
        };

        _trayIcon.Menu = [];

        NativeMenuItem quitItem = new ("Quit");
        quitItem.Click += async (_, _) => await QuitAsync();
        
        _trayIcon.Menu.Add(quitItem);

        // Avalonia creates the native tray icon only when it is attached to the application.
        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }
}

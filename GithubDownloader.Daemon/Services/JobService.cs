using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Enums;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Models;
using LoggerLib;

namespace GithubDownloader.Daemon.Services;

/// <summary>Turns requests into jobs. Everything that downloads, installs or removes something runs here.</summary>
public sealed class JobService(JobQueue queue, RepositoryService repositories, SharedSettingsService settings, EventHub events)
{
    public const string AutomaticOrigin = "auto";

    /// <exception cref="ArgumentException">The request is not complete or its kind is not known.</exception>
    /// <exception cref="KeyNotFoundException">There is no such repository or local app.</exception>
    public Job Start(StartJobRequest request, string origin, string? clientId)
    {
        // The desktop app has a session that can show the system's password dialog.
        InstallationContext installation = new(origin == "desktop" ? Platform.Avalonia : Platform.Terminal, request.Password);
        return request.Kind switch
        {
            JobKinds.Search => StartRepositoryJob(request, origin, clientId, "Checking", (context, repos) => SearchAsync(context, repos)),
            JobKinds.Update => StartRepositoryJob(request, origin, clientId, "Updating",
                (context, repos) => InstallAsync(context, repos, request, installation, clientId, reinstall: false)),
            JobKinds.Reinstall => StartRepositoryJob(request, origin, clientId, "Reinstalling",
                (context, repos) => InstallAsync(context, repos, request, installation, clientId, reinstall: true)),
            JobKinds.Download => StartRepositoryJob(request, origin, clientId, "Downloading", (context, repos) => DownloadAsync(context, repos, request)),
            JobKinds.Uninstall => StartUninstall(request, origin, clientId, installation),
            JobKinds.InstallLocal => StartLocalInstall(request, origin, clientId, installation),
            JobKinds.ReinstallLocal or JobKinds.InstallLocalVersion or JobKinds.AddLocalVersion or JobKinds.UninstallLocal =>
                StartLocalAppJob(request, origin, clientId, installation),
            _ => throw new ArgumentException($"Unknown kind of job: {request.Kind}")
        };
    }

    private Job StartRepositoryJob(StartJobRequest request, string origin, string? clientId, string verb, Func<JobContext, Repo[], Task<bool>> run)
    {
        Repo[] repos = repositories.Select(request.RepoUrls);
        if (request.RepoUrls is { Count: 1 } && repos.Length == 0) throw new KeyNotFoundException("This repository is not tracked.");
        if (request.AllowSkipped && request.RepoUrls is not { Count: 1 }) throw new ArgumentException("Choose one repository to install a skipped version.");
        string title = repos.Length == 1 && request.RepoUrls is { Count: > 0 } ? $"{verb} {repos[0].Name}" : repos.Length == 1 ? $"{verb} 1 repository" : $"{verb} {repos.Length} repositories";
        string[] targets = repos.Select(repo => repo.Id).ToArray();
        return queue.Enqueue(new JobRequest(request.Kind, targets, title, origin, clientId, repos.Length), async context =>
        {
            // Repositories may have been removed while the job waited.
            Repo[] current = targets.Length == 0 ? [] : repositories.Select(targets);
            try { return await run(context, current); }
            finally { FileManager.SaveRepos(); }
        });
    }

    private static async Task<bool> SearchAsync(JobContext context, Repo[] repos)
    {
        string last = "";
        // Asked one by one, so that cancelling does not have to wait for the whole list.
        int failed = 0;
        foreach (Repo repo in repos)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            bool succeeded = await UpdateManager.SearchForUpdates(repo, message => { last = message; context.Status(message); });
            if (!succeeded)
            {
                failed++;
                context.Error ??= last;
            }
            context.ItemFinished(Result(repo, succeeded ? HistoryStatus.Succeeded : HistoryStatus.Failed, succeeded ? null : last));
        }
        if (failed > 1) context.Error = $"{failed} of {repos.Length} checks failed. First error: {context.Error}";
        return failed == 0;
    }

    private static Func<string, IReadOnlyList<string>, Task<string?>>? ExecutablePicker(JobContext context, string? clientId) =>
        clientId is null ? null : (folder, candidates) => context.AskAsync("executable", folder, candidates);

    private static Action<Repo, HistoryStatus> Report(JobContext context)
    {
        string? reported = context.LastProblem;
        return (repo, status) =>
        {
            // A message that was already there belongs to an earlier repository.
            bool isNew = status == HistoryStatus.Failed && context.LastProblem != reported;
            reported = context.LastProblem;
            context.ItemFinished(Result(repo, status, isNew ? reported : null));
        };
    }

    private static JobItemResult Result(Repo repo, HistoryStatus status, string? message) =>
        new(repo.Url, repo.Name, status, repo.Tag, repo.IsDownloadOnly, repo.Id, message);

    /// <summary>
    /// Leaves out repositories without a version that may be installed. A single one the user asked for is refused
    /// instead: the result is then null, and the job has an error.
    /// </summary>
    private static Repo[]? WithoutSkippedVersions(JobContext context, Repo[] repos, StartJobRequest request, bool single)
    {
        if (single && (request.AllowSkipped || !repos[0].IsOfferedVersionSkipped)) return repos;
        List<Repo> rest = [];
        foreach (Repo repo in repos)
        {
            string? reason = repo.IsOfferedVersionSkipped ? $"{repo.Tag} of {repo.Name} is marked as skipped."
                : repo.Tag.Length == 0 && !repo.IsUpToDate ? repo.ReleaseStatus : null;
            if (reason is null) rest.Add(repo);
            else if (single)
            {
                context.Error = $"{reason} It is only installed if you confirm it.";
                context.ItemFinished(Result(repo, HistoryStatus.Skipped, reason));
                return null;
            }
            else context.ItemFinished(Result(repo, HistoryStatus.Skipped, reason));
        }
        return rest.ToArray();
    }

    private static async Task<bool> InstallAsync(JobContext context, Repo[] repos, StartJobRequest request, InstallationContext installation, string? clientId, bool reinstall)
    {
        if (request.CheckFirst)
        {
            foreach (Repo repo in repos)
            {
                context.Cancellation.ThrowIfCancellationRequested();
                string last = "";
                if (await UpdateManager.SearchForUpdates(repo, message => { last = message; context.Status(message); })) continue;
                context.Error = last;
                return false;
            }
        }

        bool single = request.RepoUrls is { Count: 1 } && repos.Length == 1;
        if (WithoutSkippedVersions(context, repos, request, single) is not Repo[] allowed) return false;
        repos = allowed;
        bool skipExcluded = request.SkipExcluded ?? (!single && !reinstall);
        context.BeginItems(repos.Count(repo => (!skipExcluded || !repo.ExcludedFromDownloadAll) && (reinstall || !repo.IsUpToDate && repo.Tag.Length > 0)));
        bool succeeded = single && !skipExcluded
            ? await UpdateManager.UpdateRepo(repos[0], context.Status, context.Detail, installation, reinstall, null, context.Cancellation,
                ExecutablePicker(context, clientId), context.Progress, Report(context))
            : await UpdateManager.UpdateReposAsync(repos, context.Status, context.Detail, installation, reinstall, Report(context), skipExcluded,
                null, context.Cancellation, ExecutablePicker(context, clientId), context.Progress);
        if (!succeeded) context.Error = context.LastProblem ?? "The update failed. If an administrator password was requested, check that it is correct.";
        return succeeded;
    }

    private static async Task<bool> DownloadAsync(JobContext context, Repo[] repos, StartJobRequest request)
    {
        if (WithoutSkippedVersions(context, repos, request, request.RepoUrls is { Count: 1 } && repos.Length == 1) is not Repo[] allowed) return false;
        repos = allowed;
        bool succeeded = await UpdateManager.DownloadReposAsync(repos, context.Status, context.Detail, true, Report(context),
            cancellationToken: context.Cancellation, operationProgress: context.Progress);
        if (!succeeded) context.Error = context.LastProblem ?? "Some downloads failed.";
        return succeeded;
    }

    private Job StartUninstall(StartJobRequest request, string origin, string? clientId, InstallationContext installation)
    {
        if (request.RepoUrls is not { Count: 1 }) throw new ArgumentException("Choose one repository to uninstall.");
        Repo repo = repositories.Find(request.RepoUrls[0]) ?? throw new KeyNotFoundException("This repository is not tracked.");
        if (!repo.CanUninstall) throw new ArgumentException($"{repo.Name} has no installation that can be uninstalled here.");
        return queue.Enqueue(new JobRequest(request.Kind, [repo.Id], $"Uninstalling {repo.Name}", origin, clientId, 1), async context =>
        {
            try { return await new InstallationManager(installation).UninstallAsync(repo, context.Status, context.Detail, request.PackageName); }
            finally { FileManager.SaveRepos(); }
        });
    }

    private Job StartLocalInstall(StartJobRequest request, string origin, string? clientId, InstallationContext installation)
    {
        string path = RequireFile(request.Path);
        return queue.Enqueue(new JobRequest(request.Kind, [path], $"Installing {Path.GetFileName(path)}", origin, clientId, 1), context =>
            RunLocalAsync(() => clientId is null
                ? LocalFileInstaller.InstallAsync(path, context.Status, context.Detail, installation, request.ExtractionDirectory, context.Progress)
                : LocalFileInstaller.InstallAsync(path, context.Status, context.Detail, installation, request.ExtractionDirectory,
                    ExecutablePicker(context, clientId)!, context.Progress)));
    }

    private Job StartLocalAppJob(StartJobRequest request, string origin, string? clientId, InstallationContext installation)
    {
        LocalApp app = FindLocalApp(request.LocalAppId);
        LocalAppManager manager = new(installation);
        string? path = request.Kind == JobKinds.AddLocalVersion ? RequireFile(request.Path) : request.Path;
        LocalInstallerVersion? version = request.Kind != JobKinds.InstallLocalVersion ? null
            : app.AvailableInstallerVersions.FirstOrDefault(saved => saved.Path == path) ?? throw new KeyNotFoundException("This saved installer no longer exists.");
        string verb = request.Kind == JobKinds.UninstallLocal ? "Uninstalling" : request.Kind == JobKinds.ReinstallLocal ? "Reinstalling" : "Installing";
        // Two versions of one app are two different requests.
        string[] targets = path is null ? [app.Id] : [app.Id, path];
        return queue.Enqueue(new JobRequest(request.Kind, targets, $"{verb} {app.Name}", origin, clientId, 1), context => RunLocalAsync(() => request.Kind switch
        {
            JobKinds.ReinstallLocal => manager.ReinstallAsync(app, context.Status, context.Detail, ExecutablePicker(context, clientId), context.Progress),
            JobKinds.InstallLocalVersion => manager.InstallVersionAsync(app, version!, context.Status, context.Detail, ExecutablePicker(context, clientId), context.Progress),
            JobKinds.AddLocalVersion => manager.InstallNewArchiveVersionAsync(app, path!, context.Status, context.Detail,
                ExecutablePicker(context, clientId), request.ExtractionDirectory, context.Progress),
            _ => manager.UninstallAsync(app, context.Status, context.Detail, request.PackageName)
        }));
    }

    private async Task<bool> RunLocalAsync(Func<Task<bool>> run)
    {
        try { return await run(); }
        finally { events.LocalAppsChanged(); }
    }

    /// <summary>
    /// Records the result of a package installation that went on after the daemon was stopped. A job, because nothing
    /// else can be installed until it is finished.
    /// </summary>
    public void RecoverInstallation() => queue.Enqueue(new JobRequest("recover", [], "Finishing an interrupted installation", AutomaticOrigin), async context =>
    {
        bool? succeeded = await PendingInstallation.RecoverAsync(context.Status, context.Cancellation);
        context.Error = succeeded is null ? "It is not known whether the installation finished. Check for updates and reinstall if needed."
            : "The installation that was still running failed.";
        return succeeded == true;
    });

    /// <summary>Replaces the configuration. A job, so that nothing else can start in between.</summary>
    public async Task ImportAsync(string path, string origin)
    {
        if (!queue.IsIdle) throw new BusyException();
        string source = RequireFile(path);
        Exception? failure = null;
        Job job = queue.Enqueue(new JobRequest(JobKinds.Import, [source], "Importing configuration", origin), async _ =>
        {
            try
            {
                if (source.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) await FileManager.ImportRepoConfig(source);
                else
                {
                    ConfigurationArchive.Import(source, FileManager.AppdataPath);
                    await FileManager.LoadRepos();
                }
                settings.Reload();
                events.LocalAppsChanged();
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {
                failure = exception;
                return false;
            }
        });
        await job.Completion;
        if (failure is not null) throw failure is IOException or UnauthorizedAccessException ? failure : new InvalidDataException(failure.Message);
        if (job.State != JobState.Succeeded) throw new InvalidOperationException(job.Error ?? "The import was cancelled.");
    }

    public static LocalApp FindLocalApp(string? id) => LocalApps.Store.Read().FirstOrDefault(app => app.Id == id)
        ?? throw new KeyNotFoundException("This local app no longer exists.");

    private static string RequireFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("Choose a file by its full path.");
        return File.Exists(path) ? Path.GetFullPath(path) : throw new ArgumentException("The file does not exist or cannot be read.");
    }
}

/// <summary>Looks for new releases in the interval the user chose.</summary>
public sealed class UpdateCheckTimer(JobService jobs, JobQueue queue, SharedSettingsService settings) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTime lastCheck = DateTime.UtcNow;
        DateTime lastDetails = DateTime.MinValue;
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(20));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                SharedSettingsResponse current = settings.ToResponse();
                if (!current.AutoCheckForUpdates || DateTime.UtcNow - lastCheck < TimeSpan.FromMinutes(current.CheckForUpdatesInterval) || !queue.IsIdle) continue;
                lastCheck = DateTime.UtcNow;
                try
                {
                    Job job = jobs.Start(new StartJobRequest(JobKinds.Search), JobService.AutomaticOrigin, clientId: null);
                    await job.Completion.WaitAsync(stoppingToken);
                    // Names and descriptions hardly ever change.
                    if (DateTime.UtcNow - lastDetails < TimeSpan.FromDays(1)) continue;
                    lastDetails = DateTime.UtcNow;
                    await UpdateManager.UpdateRepoDetails(UpdateManager.Repos);
                    FileManager.SaveRepos();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _ = Logger.LogE($"Automatic update check failed: {exception}");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}

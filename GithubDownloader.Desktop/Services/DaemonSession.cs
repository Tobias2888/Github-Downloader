using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using GithubDownloader.Client;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Repositories;
using LoggerLib;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Desktop.Services;

/// <summary>
/// The daemon's state as this app shows it, and the way to change it. Everything here belongs to the UI thread.
/// Views edit the repositories directly; the changed values are collected for a moment and sent to the daemon.
/// </summary>
/// <param name="settings">Returns the shared settings to keep up to date.</param>
public sealed class DaemonSession(Func<SharedSettings> settings) : IAsyncDisposable
{
    private const string LostMessage =
        "The connection to the background service was lost. A package that was being installed is still finished; see History.";
    private const int KeptLogLines = 1000;
    private static readonly HashSet<string> EditableProperties =
    [
        nameof(Repo.DownloadPath), nameof(Repo.SaveFileAnyway), nameof(Repo.AutoExtract), nameof(Repo.CreateArchiveLauncher),
        nameof(Repo.NewFileName), nameof(Repo.ExcludedFromDownloadAll), nameof(Repo.IncludePrereleases), nameof(Repo.TargetTag),
        nameof(Repo.AssetRule), nameof(Repo.AssetName)
    ];

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<Repo, RepoState> _states = [];
    private readonly List<JobResponse> _jobs = [];
    private readonly List<Follower> _followers = [];
    private readonly SemaphoreSlim _saving = new(1, 1);
    private DispatcherTimer? _saveTimer;
    private UpdateSharedSettingsRequest _waitingSettings = new();
    private UpdateSharedSettingsRequest _sendingSettings = new();
    private SharedSettingsResponse? _receivedSettings;
    private DaemonClient? _client;
    private DaemonConnection? _connection;
    private bool _applying;
    private int _reordering;
    private List<string> _receivedOrder = [];
    private bool _orderReceivedMeanwhile;

    /// <summary>What the daemon last sent about a repository, and the edits it does not know yet.</summary>
    private sealed class RepoState
    {
        public RepoResponse? Received;
        public HashSet<string> Waiting = [];
        public HashSet<string> Sending = [];

        public bool IsEdited(string property) => Waiting.Contains(property) || Sending.Contains(property);
    }

    private sealed record Follower(string JobId, Action<JobResponse>? Changed, TaskCompletionSource<JobResponse> Finished);

    /// <summary>Always the same collection, so views can stay bound to it.</summary>
    public ObservableCollection<Repo> Repos { get; } = [];
    public IReadOnlyList<LocalApp> LocalApps { get; private set; } = [];
    public DaemonStatusResponse? Status { get; private set; }

    /// <summary>All unfinished jobs and some finished ones, oldest first, each with its whole log.</summary>
    public IReadOnlyList<JobResponse> Jobs => _jobs;

    /// <summary>Why the daemon cannot be used, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>True from the start until the daemon's state was received or cannot be; <see cref="Repos"/> is still empty.</summary>
    public bool IsConnecting { get; private set; }
    public bool IsServerMode { get; private set; }

    /// <summary>Completes when the daemon's state was received or cannot be.</summary>
    public Task Ready => _ready.Task;

    public DaemonClient Client => _client ?? throw new DaemonUnavailableException("GitHub Downloader's background service is not running.");

    /// <summary>Raised after repositories were added, removed, moved or changed by the daemon.</summary>
    public event Action? ReposChanged;
    /// <summary>Raised after the daemon sent settings; not for this app's own edits.</summary>
    public event Action? SettingsChanged;
    public event Action? LocalAppsChanged;
    public event Action? StatusChanged;
    /// <summary>Raised when <see cref="Problem"/> or <see cref="IsConnecting"/> changed.</summary>
    public event Action? ConnectionChanged;
    public event Action<JobResponse>? JobChanged;
    /// <summary>Raised with a message for the user when an edit could not be saved.</summary>
    public event Action<string>? SaveFailed;

    public void Connect(DaemonClient client)
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _saveTimer.Tick += (_, _) => _ = SaveChangesAsync();
        Repos.CollectionChanged += Repos_OnCollectionChanged;
        client.EnableAnswers();
        _client = client;
        IsConnecting = true;
        ConnectionChanged?.Invoke();
        _connection = new DaemonConnection(client, OnEventAsync, OnUnavailableAsync);
        _connection.Start();
    }

    /// <summary>Errors that already hold a message for the user.</summary>
    public static bool IsExpected(Exception exception) => exception is DaemonRequestException or DaemonUnavailableException;

    private async Task OnEventAsync(ServerEvent item)
    {
        // Read here, so that a long list does not hold up the UI.
        Action? apply = item.Name switch
        {
            EventNames.Snapshot => Prepare<SnapshotEvent>(item, ApplySnapshot),
            EventNames.Repos => Prepare<List<RepoResponse>>(item, ApplyRepos),
            EventNames.Repo => Prepare<RepoResponse>(item, ApplyRepo),
            EventNames.Settings => Prepare<SharedSettingsResponse>(item, ApplySettings),
            EventNames.LocalApps => Prepare<List<LocalApp>>(item, ApplyLocalApps),
            EventNames.Job => Prepare<JobResponse>(item, ApplyJob),
            EventNames.Status => Prepare<DaemonStatusResponse>(item, ApplyStatus),
            _ => null
        };
        if (apply is not null) await Dispatcher.UIThread.InvokeAsync(apply);
    }

    private static Action Prepare<T>(ServerEvent item, Action<T> apply)
    {
        T data = item.Read<T>();
        return () => apply(data);
    }

    private async Task OnUnavailableAsync(DaemonUnavailableException exception) => await Dispatcher.UIThread.InvokeAsync(() =>
    {
        Problem = exception.Message;
        IsConnecting = false;
        IsServerMode = exception is ServerModeException;
        foreach (JobResponse job in _jobs.Where(IsOpen).ToArray()) ChangeJob(Lost(job));
        ConnectionChanged?.Invoke();
        _ready.TrySetResult();
    });

    private void ApplySnapshot(SnapshotEvent snapshot)
    {
        Problem = null;
        IsServerMode = false;
        IsConnecting = false;
        ConnectionChanged?.Invoke();
        ApplyStatus(snapshot.Status);
        ApplySettings(snapshot.Settings);
        ApplyRepos(snapshot.Repos);
        ApplyLocalApps(snapshot.LocalApps);

        // The daemon forgets its jobs when it restarts.
        foreach (JobResponse job in _jobs.Where(job => IsOpen(job) && snapshot.Jobs.All(other => other.Id != job.Id)).ToArray()) ChangeJob(Lost(job));
        foreach (JobResponse job in snapshot.Jobs)
        {
            // Jobs that ended before this connection are no news.
            if (IsOpen(job) || _jobs.Any(other => other.Id == job.Id && IsOpen(other))) ChangeJob(job);
        }
        _ready.TrySetResult();
    }

    private void ApplyStatus(DaemonStatusResponse status)
    {
        Status = status;
        StatusChanged?.Invoke();
    }

    private void ApplyLocalApps(List<LocalApp> apps)
    {
        LocalApps = apps;
        LocalAppsChanged?.Invoke();
    }

    // Repositories

    private void ApplyRepos(List<RepoResponse> responses)
    {
        _receivedOrder = responses.Select(response => response.Url).ToList();
        // While the user's own order is on its way, an older one must not move the rows back.
        _orderReceivedMeanwhile = _reordering > 0;
        _applying = true;
        try
        {
            foreach (Repo removed in Repos.Where(repo => responses.All(response => response.Url != repo.Url)).ToArray()) Repos.Remove(removed);
            for (int index = 0; index < responses.Count; index++)
            {
                RepoResponse response = responses[index];
                Repo? repo = Repos.FirstOrDefault(existing => existing.Url == response.Url);
                if (repo is null) Repos.Insert(Math.Min(index, Repos.Count), RepoContracts.ToRepo(response));
            }
            if (_reordering == 0) ApplyOrder();
        }
        finally { _applying = false; }

        foreach (RepoResponse response in responses) Apply(response, Repos.First(repo => repo.Url == response.Url));
        ReposChanged?.Invoke();
    }

    private void ApplyOrder()
    {
        bool applying = _applying;
        _applying = true;
        try
        {
            for (int index = 0; index < _receivedOrder.Count && index < Repos.Count; index++)
            {
                if (Repos[index].Url == _receivedOrder[index]) continue;
                int current = Repos.ToList().FindIndex(repo => repo.Url == _receivedOrder[index]);
                if (current >= 0) Repos.Move(current, index);
            }
        }
        finally { _applying = applying; }
    }

    private void ApplyRepo(RepoResponse response)
    {
        if (Repos.FirstOrDefault(repo => repo.Url == response.Url) is not Repo repo) return;
        Apply(response, repo);
        ReposChanged?.Invoke();
    }

    private void Apply(RepoResponse response, Repo repo)
    {
        RepoState state = StateOf(repo);
        state.Received = response;
        response = KeepEdits(response, repo, state);
        bool applying = _applying;
        _applying = true;
        try { RepoContracts.Apply(response, repo); }
        finally { _applying = applying; }
    }

    /// <summary>What the user just entered must not jump back because the daemon sent something else meanwhile.</summary>
    private static RepoResponse KeepEdits(RepoResponse response, Repo repo, RepoState state)
    {
        if (state.IsEdited(nameof(Repo.DownloadPath))) response = response with { DownloadPath = repo.DownloadPath };
        if (state.IsEdited(nameof(Repo.SaveFileAnyway))) response = response with { SaveFileAnyway = repo.SaveFileAnyway };
        if (state.IsEdited(nameof(Repo.AutoExtract))) response = response with { AutoExtract = repo.AutoExtract };
        if (state.IsEdited(nameof(Repo.CreateArchiveLauncher))) response = response with { CreateArchiveLauncher = repo.CreateArchiveLauncher };
        if (state.IsEdited(nameof(Repo.NewFileName))) response = response with { NewFileName = repo.NewFileName };
        if (state.IsEdited(nameof(Repo.ExcludedFromDownloadAll))) response = response with { ExcludedFromDownloadAll = repo.ExcludedFromDownloadAll };
        if (state.IsEdited(nameof(Repo.IncludePrereleases))) response = response with { IncludePrereleases = repo.IncludePrereleases };
        if (state.IsEdited(nameof(Repo.TargetTag))) response = response with { TargetTag = repo.TargetTag };
        if (state.IsEdited(nameof(Repo.AssetRule))) response = response with { AssetRule = repo.AssetRule };
        // The selection is a position, which means nothing in another list of files.
        if (state.IsEdited(nameof(Repo.AssetName)) && response.AssetNames.SequenceEqual(repo.AssetNames))
            response = response with { SavedDownloadAssetIndex = repo.SavedDownloadAssetIndex };
        return response;
    }

    private RepoState StateOf(Repo repo)
    {
        if (!_states.TryGetValue(repo, out RepoState? state)) _states[repo] = state = new RepoState();
        return state;
    }

    private void Repos_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        foreach (Repo removed in _states.Keys.Where(repo => !Repos.Contains(repo)).ToArray())
        {
            removed.PropertyChanged -= Repo_OnPropertyChanged;
            _states.Remove(removed);
        }
        foreach (Repo repo in Repos.Where(repo => !_states.ContainsKey(repo)))
        {
            repo.PropertyChanged += Repo_OnPropertyChanged;
            StateOf(repo);
        }
        if (!_applying && args.Action == NotifyCollectionChangedAction.Move) _ = ReorderAsync();
    }

    private async Task ReorderAsync()
    {
        _reordering++;
        bool failed = false;
        try { await Client.ReorderRepositoriesAsync(Repos.Select(repo => repo.Url).ToArray()); }
        catch (Exception exception) when (IsExpected(exception))
        {
            failed = true;
            SaveFailed?.Invoke($"The order was not saved: {exception.Message}");
        }
        finally { _reordering--; }
        if (_reordering == 0 && (failed || _orderReceivedMeanwhile)) ApplyOrder();
    }

    private void Repo_OnPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_applying || sender is not Repo repo || args.PropertyName is not string name || !EditableProperties.Contains(name)) return;
        // Clearing the offered release also announces this, but selects nothing.
        if (name == nameof(Repo.AssetName) && repo.AssetNames.Count == 0) return;
        StateOf(repo).Waiting.Add(name);
        RestartSaveTimer();
    }

    private static UpdateRepoRequest CreateRequest(Repo repo, HashSet<string> edits)
    {
        bool rule = edits.Contains(nameof(Repo.AssetRule));
        bool selection = edits.Contains(nameof(Repo.AssetName)) && !repo.HasAssetRule && repo.DownloadAssetIndex >= 0;
        return new UpdateRepoRequest(
            DownloadPath: edits.Contains(nameof(Repo.DownloadPath)) ? repo.DownloadPath : null,
            SaveFileAnyway: edits.Contains(nameof(Repo.SaveFileAnyway)) ? repo.SaveFileAnyway : null,
            NewFileName: edits.Contains(nameof(Repo.NewFileName)) ? repo.NewFileName : null,
            ExcludedFromDownloadAll: edits.Contains(nameof(Repo.ExcludedFromDownloadAll)) ? repo.ExcludedFromDownloadAll : null,
            TargetTag: edits.Contains(nameof(Repo.TargetTag)) ? repo.TargetTag : null,
            DownloadAssetIndex: selection ? repo.DownloadAssetIndex : null,
            AutoExtract: edits.Contains(nameof(Repo.AutoExtract)) ? repo.AutoExtract : null,
            AssetRule: rule ? repo.AssetRule : null,
            IncludePrereleases: edits.Contains(nameof(Repo.IncludePrereleases)) ? repo.IncludePrereleases : null,
            CreateArchiveLauncher: edits.Contains(nameof(Repo.CreateArchiveLauncher)) ? repo.CreateArchiveLauncher : null);
    }

    // Settings

    private void ApplySettings(SharedSettingsResponse response)
    {
        _receivedSettings = response;
        SharedSettings target = settings();
        target.AutoCheckForUpdates = response.AutoCheckForUpdates;
        target.CheckForUpdatesInterval = response.CheckForUpdatesInterval;
        target.GlobalDownloadPath = response.GlobalDownloadPath;
        target.DefaultAssetRule = response.DefaultAssetRule;
        target.LocalInstallerVersionsToKeep = response.LocalInstallerVersionsToKeep == -1 ? null : response.LocalInstallerVersionsToKeep;
        target.LogsToKeep = response.LogsToKeep;
        Change(target, _sendingSettings);
        Change(target, _waitingSettings);
        SettingsChanged?.Invoke();
    }

    /// <summary>Applies the change here at once and saves it with the next edits.</summary>
    public void ChangeSettings(UpdateSharedSettingsRequest change)
    {
        Change(settings(), change);
        _waitingSettings = Merge(_waitingSettings, change);
        RestartSaveTimer();
    }

    /// <summary>Changes settings and returns when the daemon applied them.</summary>
    /// <exception cref="DaemonRequestException">The daemon refused.</exception>
    /// <exception cref="DaemonUnavailableException">The daemon is not there.</exception>
    public async Task UpdateSettingsAsync(UpdateSharedSettingsRequest change) => ApplySettings(await Client.UpdateSettingsAsync(change));

    private static void Change(SharedSettings target, UpdateSharedSettingsRequest change)
    {
        if (change.AutoCheckForUpdates is bool autoCheck) target.AutoCheckForUpdates = autoCheck;
        if (change.CheckForUpdatesInterval is int interval) target.CheckForUpdatesInterval = interval;
        if (change.GlobalDownloadPath is string path) target.GlobalDownloadPath = path;
        if (change.DefaultAssetRule is string rule) target.DefaultAssetRule = rule;
        if (change.LocalInstallerVersionsToKeep is int versions) target.LocalInstallerVersionsToKeep = versions == -1 ? null : versions;
        if (change.LogsToKeep is int logs) target.LogsToKeep = logs;
    }

    private static UpdateSharedSettingsRequest Merge(UpdateSharedSettingsRequest first, UpdateSharedSettingsRequest second) => new(
        second.AutoCheckForUpdates ?? first.AutoCheckForUpdates,
        second.CheckForUpdatesInterval ?? first.CheckForUpdatesInterval,
        second.GlobalDownloadPath ?? first.GlobalDownloadPath,
        second.DefaultAssetRule ?? first.DefaultAssetRule,
        second.LocalInstallerVersionsToKeep ?? first.LocalInstallerVersionsToKeep,
        second.LogsToKeep ?? first.LogsToKeep);

    public async Task UpdateWebAccessAsync(UpdateWebAccessRequest change)
    {
        WebAccessResponse web = await Client.UpdateWebAsync(change);
        if (Status is not null) ApplyStatus(Status with { Web = web });
    }

    // Saving

    private void RestartSaveTimer()
    {
        _saveTimer?.Stop();
        _saveTimer?.Start();
    }

    /// <summary>Sends all edits now. A value the daemon refuses goes back to what the daemon has.</summary>
    public async Task SaveChangesAsync()
    {
        _saveTimer?.Stop();
        // One after another, so that a later edit never arrives before an earlier one.
        await _saving.WaitAsync();
        try
        {
            if (_waitingSettings != new UpdateSharedSettingsRequest()) await SaveSettingsAsync();
            foreach ((Repo repo, RepoState state) in _states.Where(entry => entry.Value.Waiting.Count > 0).ToArray()) await SaveAsync(repo, state);
        }
        finally { _saving.Release(); }
    }

    private async Task SaveSettingsAsync()
    {
        _sendingSettings = _waitingSettings;
        _waitingSettings = new UpdateSharedSettingsRequest();
        SharedSettingsResponse? before = _receivedSettings;
        SharedSettingsResponse? response = before;
        bool failed = false;
        try { response = await Client.UpdateSettingsAsync(_sendingSettings); }
        catch (Exception exception) when (IsExpected(exception))
        {
            failed = true;
            SaveFailed?.Invoke($"The setting was not saved: {exception.Message}");
        }
        _sendingSettings = new UpdateSharedSettingsRequest();
        if (failed) response = _receivedSettings;
        // An event that arrived meanwhile may be newer than the answer.
        else if (!ReferenceEquals(before, _receivedSettings)) return;
        if (response is not null) ApplySettings(response);
    }

    private async Task SaveAsync(Repo repo, RepoState state)
    {
        UpdateRepoRequest request = CreateRequest(repo, state.Waiting);
        state.Sending = state.Waiting;
        state.Waiting = [];
        RepoResponse? before = state.Received;
        RepoResponse? response = before;
        bool failed = false;
        try
        {
            if (request != new UpdateRepoRequest()) response = await Client.UpdateRepositoryAsync(repo.Url, request);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            failed = true;
            SaveFailed?.Invoke($"The change to {repo.Name} was not saved: {exception.Message}");
        }
        state.Sending = [];
        if (failed) response = state.Received;
        // An event that arrived meanwhile may be newer than the answer.
        else if (!ReferenceEquals(before, state.Received)) return;
        if (response is not null) Apply(response, repo);
    }

    // Jobs

    public static bool IsOpen(JobResponse job) => job.State is JobStates.Queued or JobStates.Running;

    /// <summary>Whether a job is about to change this repository or its installation.</summary>
    public bool IsInUse(Repo repo) => _jobs.Any(job => IsOpen(job) && job.Kind != JobKinds.Search && job.Targets.Contains(repo.Url));

    /// <summary>Starts a job and returns its last state when it has ended in any way.</summary>
    /// <param name="changed">Gets each new state, with the whole log.</param>
    /// <exception cref="DaemonRequestException">The daemon refused.</exception>
    /// <exception cref="DaemonUnavailableException">The daemon is not there.</exception>
    public async Task<JobResponse> RunJobAsync(StartJobRequest request, Action<JobResponse>? changed = null)
    {
        // A job uses the settings the user sees.
        await SaveChangesAsync();
        JobResponse started = await Client.StartJobAsync(request);
        _ = Logger.LogI($"Job {started.Id} started: {started.Kind}");
        // Its first events may have been faster than the answer and are newer then.
        if (_jobs.All(job => job.Id != started.Id)) ChangeJob(started);
        JobResponse current = _jobs.First(job => job.Id == started.Id);
        changed?.Invoke(current);
        if (!IsOpen(current)) return current;

        Follower follower = new(started.Id, changed, new TaskCompletionSource<JobResponse>(TaskCreationOptions.RunContinuationsAsynchronously));
        _followers.Add(follower);
        return await follower.Finished.Task;
    }

    private void ApplyJob(JobResponse job) => ChangeJob(job);

    private void ChangeJob(JobResponse job)
    {
        int index = _jobs.FindIndex(other => other.Id == job.Id);
        if (index >= 0)
        {
            // Events hold only the lines that are new.
            List<OperationLogEntry> known = _jobs[index].Progress.Logs;
            long last = known.Count > 0 ? known[^1].Sequence : 0;
            List<OperationLogEntry> logs = known.Concat(job.Progress.Logs.Where(entry => entry.Sequence > last)).TakeLast(KeptLogLines).ToList();
            job = job with { Progress = job.Progress with { Logs = logs } };
            _jobs[index] = job;
        }
        else
        {
            _jobs.Add(job);
            foreach (JobResponse old in _jobs.Where(other => !IsOpen(other) && other.Id != job.Id).SkipLast(10).ToArray()) _jobs.Remove(old);
        }

        JobChanged?.Invoke(job);
        foreach (Follower follower in _followers.Where(follower => follower.JobId == job.Id).ToArray())
        {
            follower.Changed?.Invoke(job);
            if (IsOpen(job)) continue;
            _followers.Remove(follower);
            follower.Finished.TrySetResult(job);
        }
        if (!IsOpen(job)) _ = Logger.LogI($"Job {job.Id} {job.State}");
    }

    private static JobResponse Lost(JobResponse job)
    {
        long last = job.Progress.Logs.Count > 0 ? job.Progress.Logs[^1].Sequence : 0;
        return job with
        {
            State = JobStates.Failed, Error = LostMessage, WaitingForInput = false, Prompt = null,
            Progress = job.Progress with
            {
                IsRunning = false, Indeterminate = false, Success = false, Error = LostMessage, Transfer = null,
                Logs = [new OperationLogEntry(DateTime.UtcNow, LostMessage, "error", last + 1)]
            }
        };
    }

    public async ValueTask DisposeAsync()
    {
        _saveTimer?.Stop();
        if (_connection is not null) await _connection.DisposeAsync();
        _client?.Dispose();
        _connection = null;
        _client = null;
    }
}

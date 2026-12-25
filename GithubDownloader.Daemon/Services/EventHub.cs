using System.Text.Json;
using System.Threading.Channels;
using GithubDownloader.Core;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Repositories;
using LoggerLib;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Daemon.Services;

/// <param name="Json">One line of JSON.</param>
public sealed record DaemonEvent(string Name, string Json);

/// <summary>One connected client. Ends when it cannot keep up; it then reconnects and starts from a new snapshot.</summary>
public sealed class EventSubscription(string? clientId)
{
    internal readonly Channel<DaemonEvent> Channel = System.Threading.Channels.Channel.CreateBounded<DaemonEvent>(
        new BoundedChannelOptions(512) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public string? ClientId { get; } = clientId;
    public ChannelReader<DaemonEvent> Events => Channel.Reader;

    internal void Send(DaemonEvent item)
    {
        if (!Channel.Writer.TryWrite(item)) Channel.Writer.TryComplete();
    }
}

/// <summary>
/// Sends every change to all connected clients. Changes are collected for a moment first, so that a fast download
/// or an update check of many repositories does not flood them.
/// </summary>
public sealed class EventHub : BackgroundService
{
    private static readonly TimeSpan CollectTime = TimeSpan.FromMilliseconds(100);

    private readonly JobQueue _queue;
    private readonly SharedSettingsService _settings;
    private readonly DaemonState _state;

    // Held while events are built and sent, so a new client gets its snapshot between two rounds and misses nothing.
    private readonly object _publishLock = new();
    private readonly List<EventSubscription> _subscriptions = [];
    private readonly Dictionary<Job, long> _sentLogLines = [];

    // Only guards the fields below; never held while calling other code.
    private readonly object _changesLock = new();
    private readonly SemaphoreSlim _changed = new(0, 1);
    private Changes _changes = new();

    private sealed class Changes
    {
        public readonly HashSet<Repo> Repos = [];
        public readonly HashSet<Job> Jobs = [];
        public bool RepoList;
        public bool Settings;
        public bool LocalApps;
        public bool Status;
    }

    public EventHub(JobQueue queue, SharedSettingsService settings, DaemonState state)
    {
        _queue = queue;
        _settings = settings;
        _state = state;
        queue.Changed += OnJobChanged;
        settings.Changed += OnSettingsChanged;
        state.Changed += OnStatusChanged;
        UpdateManager.RepositoryChanged += OnRepositoryChanged;
        UpdateManager.RepositoryListChanged += OnRepositoryListChanged;
    }

    public override void Dispose()
    {
        _queue.Changed -= OnJobChanged;
        _settings.Changed -= OnSettingsChanged;
        _state.Changed -= OnStatusChanged;
        UpdateManager.RepositoryChanged -= OnRepositoryChanged;
        UpdateManager.RepositoryListChanged -= OnRepositoryListChanged;
        base.Dispose();
    }

    public int SubscriberCount
    {
        get { lock (_publishLock) return _subscriptions.Count; }
    }

    private void OnJobChanged(Job job) => Mark(changes => changes.Jobs.Add(job));
    private void OnSettingsChanged() => Mark(changes => changes.Settings = true);
    private void OnStatusChanged() => Mark(changes => changes.Status = true);
    private void OnRepositoryChanged(Repo repo) => Mark(changes => changes.Repos.Add(repo));
    private void OnRepositoryListChanged() => Mark(changes => changes.RepoList = true);
    public void LocalAppsChanged() => Mark(changes => changes.LocalApps = true);

    private void Mark(Action<Changes> mark)
    {
        lock (_changesLock)
        {
            mark(_changes);
            if (_changed.CurrentCount == 0) _changed.Release();
        }
    }

    /// <summary>The first event is always a snapshot of everything.</summary>
    public EventSubscription Subscribe(string? clientId, string origin)
    {
        EventSubscription subscription = new(clientId);
        lock (_publishLock)
        {
            subscription.Send(CreateEvent(EventNames.Snapshot, new SnapshotEvent(
                _state.GetStatus(),
                ReadRepositories(),
                _settings.ToResponse(),
                LocalApps.Store.Read().ToList(),
                _queue.Jobs.Select(job => _queue.ToResponse(job, clientId)).ToList())));
            _subscriptions.Add(subscription);
        }
        if (clientId is not null) _queue.ClientConnected(clientId);
        _ = Logger.LogI($"Client connected: {origin}");
        return subscription;
    }

    public void Unsubscribe(EventSubscription subscription, string origin)
    {
        lock (_publishLock) _subscriptions.Remove(subscription);
        if (subscription.ClientId is not null) _queue.ClientDisconnected(subscription.ClientId);
        _ = Logger.LogI($"Client disconnected: {origin}");
    }

    public static List<RepoResponse> ReadRepositories()
    {
        lock (UpdateManager.RepositoriesLock) return UpdateManager.Repos.Select(RepoContracts.ToResponse).ToList();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _changed.WaitAsync(stoppingToken);
                Publish();
                await Task.Delay(CollectTime, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Clients that got no event would show old data, so let them start over.
                _ = Logger.LogE($"Sending events failed: {exception}");
                lock (_publishLock)
                    foreach (EventSubscription subscription in _subscriptions) subscription.Channel.Writer.TryComplete();
            }
        }
    }

    private void Publish()
    {
        lock (_publishLock)
        {
            Changes changes;
            lock (_changesLock)
            {
                changes = _changes;
                _changes = new Changes();
            }

            List<DaemonEvent> events = [];
            if (changes.Status) events.Add(CreateEvent(EventNames.Status, _state.GetStatus()));
            if (changes.Settings) events.Add(CreateEvent(EventNames.Settings, _settings.ToResponse()));
            if (changes.RepoList) events.Add(CreateEvent(EventNames.Repos, ReadRepositories()));
            else
            {
                foreach (Repo repo in changes.Repos)
                {
                    RepoResponse response;
                    lock (UpdateManager.RepositoriesLock)
                    {
                        if (!UpdateManager.Repos.Contains(repo)) continue;
                        response = RepoContracts.ToResponse(repo);
                    }
                    events.Add(CreateEvent(EventNames.Repo, response));
                }
            }
            if (changes.LocalApps) events.Add(CreateEvent(EventNames.LocalApps, LocalApps.Store.Read()));
            foreach (EventSubscription subscription in _subscriptions)
                foreach (DaemonEvent item in events) subscription.Send(item);

            foreach (Job job in changes.Jobs) PublishJob(job);
        }
    }

    private void PublishJob(Job job)
    {
        long sent = _sentLogLines.GetValueOrDefault(job);
        JobResponse response = _queue.ToResponse(job, clientId: null, afterSequence: sent);
        long last = response.Progress.Logs.Count > 0 ? response.Progress.Logs[^1].Sequence : sent;
        DaemonEvent forOthers = CreateEvent(EventNames.Job, response);
        foreach (EventSubscription subscription in _subscriptions)
        {
            // Only the client that started the job gets to see its question.
            bool ownsPrompt = response.WaitingForInput && subscription.ClientId is not null && subscription.ClientId == job.Request.ClientId;
            subscription.Send(ownsPrompt
                ? CreateEvent(EventNames.Job, response with { Prompt = _queue.ToResponse(job, subscription.ClientId).Prompt })
                : forOthers);
        }

        if (response.State is JobStates.Queued or JobStates.Running) _sentLogLines[job] = last;
        else _sentLogLines.Remove(job);
    }

    private static DaemonEvent CreateEvent<T>(string name, T data) => new(name, JsonSerializer.Serialize(data, ContractJson.Options));
}

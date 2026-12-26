using System.Diagnostics;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Operations;
using LoggerLib;

namespace GithubDownloader.Daemon.Services;

public enum JobState { Queued, Running, Succeeded, Failed, Cancelled }

/// <param name="Kind">What the job does, such as "update"; with the targets it identifies equal requests.</param>
/// <param name="Targets">IDs of repositories or local apps, or file paths the job works on.</param>
/// <param name="Origin">The interface that asked: desktop, cli, web or auto.</param>
/// <param name="ClientId">The connected client that is asked questions, or null if nobody can answer.</param>
public sealed record JobRequest(string Kind, IReadOnlyList<string> Targets, string Title, string Origin,
    string? ClientId = null, int TotalItems = 0);

/// <summary>A question that only the client that started the job may answer.</summary>
public sealed record JobPrompt(string Id, string Kind, string Text, IReadOnlyList<string> Choices);

/// <summary>What a job may do while it runs.</summary>
public sealed class JobContext
{
    private readonly JobQueue _queue;
    private readonly Job _job;

    internal JobContext(JobQueue queue, Job job, CancellationToken cancellation)
    {
        _queue = queue;
        _job = job;
        Cancellation = cancellation;
    }

    public CancellationToken Cancellation { get; }

    /// <summary>The reason shown to clients when the job returns false.</summary>
    public string? Error { get; set; }

    /// <summary>The last message that names a failure, usually the package manager's own words.</summary>
    public string? LastProblem { get; private set; }

    public void Status(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (message.StartsWith("Checking for ", StringComparison.Ordinal)) _job.Tracker.StartItem();
        _job.Tracker.Log(message);
        _queue.NotifyChanged(_job);
    }

    public void Detail(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (message.Contains("fail", StringComparison.OrdinalIgnoreCase) || message.Contains("error", StringComparison.OrdinalIgnoreCase)
            || message.StartsWith("E: ", StringComparison.Ordinal)) LastProblem = message;
        _job.Tracker.Log(message, "detail");
        _queue.NotifyChanged(_job);
    }

    public void Progress(OperationProgress progress)
    {
        _job.Tracker.SetOperationProgress(progress);
        _queue.NotifyChanged(_job);
    }

    public void ItemFinished(JobItemResult result)
    {
        _job.AddResult(result);
        _queue.NotifyChanged(_job);
    }

    /// <summary>Starts counting items from the beginning, for a job that works in two passes.</summary>
    public void BeginItems(int count) => _job.Tracker.BeginItems(count);

    /// <summary>Returns null if there is no answer: refused, timed out, or the client is gone.</summary>
    public Task<string?> AskAsync(string kind, string text, IReadOnlyList<string> choices) =>
        _queue.AskAsync(_job, kind, text, choices, Cancellation);
}

public sealed class Job
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Job(string id, JobRequest request, Func<JobContext, Task<bool>> run)
    {
        Id = id;
        Request = request;
        Run = run;
    }

    public string Id { get; }
    public JobRequest Request { get; }
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public JobState State { get; internal set; }
    public string? Error { get; internal set; }
    public OperationTracker Tracker { get; } = new();

    private readonly List<JobItemResult> _results = [];

    public IReadOnlyList<JobItemResult> Results
    {
        get { lock (_results) return _results.ToArray(); }
    }

    internal void AddResult(JobItemResult result)
    {
        lock (_results) _results.Add(result);
    }

    public bool IsFinished => State is JobState.Succeeded or JobState.Failed or JobState.Cancelled;

    /// <summary>Completes when the job has finished in any way; never fails.</summary>
    public Task Completion => _completion.Task;

    internal CancellationTokenSource Cancellation { get; } = new();

    /// <summary>Dropped when the job ends, because it may hold a password.</summary>
    internal Func<JobContext, Task<bool>>? Run { get; set; }
    internal JobPrompt? Prompt { get; set; }
    internal TaskCompletionSource<string?>? Answer { get; set; }
    internal void Complete() => _completion.TrySetResult();

    internal bool Matches(JobRequest request) => Request.Kind == request.Kind
        && Request.Targets.ToHashSet(StringComparer.Ordinal).SetEquals(request.Targets);
}

/// <summary>
/// Runs one job at a time in the order they were requested. Jobs belong to the daemon: they continue when the
/// client that started them is gone, and every client can see and cancel them.
/// </summary>
public sealed class JobQueue : IAsyncDisposable
{
    private const int KeptFinishedJobs = 20;

    private readonly object _lock = new();
    private readonly List<Job> _jobs = [];
    // How many connections each client has; a new one may open before the old one is noticed to be gone.
    private readonly Dictionary<string, int> _clients = new(StringComparer.Ordinal);
    private Task _worker = Task.CompletedTask;
    private bool _stopping;

    /// <summary>How long a question waits for its answer.</summary>
    public TimeSpan PromptTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a question waits for a client that lost its connection.</summary>
    public TimeSpan ReconnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Raised on any thread, never while the queue is locked.</summary>
    public event Action<Job>? Changed;

    /// <summary>All unfinished jobs and the most recent finished ones, oldest first.</summary>
    public IReadOnlyList<Job> Jobs
    {
        get { lock (_lock) return _jobs.ToArray(); }
    }

    public bool IsIdle
    {
        get { lock (_lock) return _jobs.All(job => job.IsFinished); }
    }

    public Job? Find(string id)
    {
        lock (_lock) return _jobs.FirstOrDefault(job => job.Id == id);
    }

    /// <summary>Adds a job, or returns the unfinished one that already does the same.</summary>
    /// <exception cref="InvalidOperationException">The daemon is stopping.</exception>
    public Job Enqueue(JobRequest request, Func<JobContext, Task<bool>> run)
    {
        Job job;
        lock (_lock)
        {
            if (_stopping) throw new InvalidOperationException("GitHub Downloader is stopping.");
            Job? existing = _jobs.FirstOrDefault(other => !other.IsFinished && !other.Cancellation.IsCancellationRequested
                && other.Matches(request));
            if (existing is not null) return existing;

            string id;
            do id = Guid.NewGuid().ToString("N")[..8]; while (_jobs.Any(other => other.Id == id));
            job = new Job(id, request, run);
            _jobs.Add(job);
            foreach (Job old in _jobs.Where(other => other.IsFinished).SkipLast(KeptFinishedJobs).ToArray()) _jobs.Remove(old);
            // Not the caller's context: a job must not inherit the request that happened to start the worker.
            if (_worker.IsCompleted)
                using (ExecutionContext.SuppressFlow()) _worker = Task.Run(RunJobsAsync);
        }
        _ = Logger.LogI($"Job {job.Id} queued by {request.Origin}: {request.Kind} (items {request.TotalItems})");
        NotifyChanged(job);
        return job;
    }

    /// <summary>Returns false if there is no such unfinished job.</summary>
    public bool Cancel(string id, string origin)
    {
        Job? job;
        bool wasQueued = false;
        lock (_lock)
        {
            job = _jobs.FirstOrDefault(other => other.Id == id && !other.IsFinished);
            if (job is null) return false;
            if (job.State == JobState.Queued)
            {
                wasQueued = true;
                Finish(job, JobState.Cancelled, null);
            }
        }
        _ = Logger.LogI($"Job {id} cancelled by {origin}");
        // Runs callbacks of the job, so not while the queue is locked.
        if (!wasQueued) job.Cancellation.Cancel();
        NotifyChanged(job);
        return true;
    }

    /// <summary>Returns false if the question is no longer open or belongs to another client.</summary>
    public bool Answer(string id, string promptId, string? clientId, string? answer)
    {
        TaskCompletionSource<string?>? waiting;
        lock (_lock)
        {
            Job? job = _jobs.FirstOrDefault(other => other.Id == id);
            if (job?.Prompt is null || job.Prompt.Id != promptId || job.Request.ClientId is null || job.Request.ClientId != clientId) return false;
            if (answer is not null && !job.Prompt.Choices.Contains(answer) && !IsFileInside(job.Prompt, answer)) return false;
            waiting = job.Answer;
        }
        return waiting?.TrySetResult(answer) == true;
    }

    // The desktop app lets the user browse the extracted files, because the program may not look like one.
    private static bool IsFileInside(JobPrompt prompt, string path) => prompt.Kind == "executable" && Path.IsPathFullyQualified(path)
        && Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(prompt.Text)) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
        && File.Exists(path);

    /// <summary>Shows which repository the running job works on.</summary>
    public void SetCurrentItem(string name)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(other => other.State == JobState.Running);
        if (job is null) return;
        job.Tracker.SetCurrentItem(name);
        NotifyChanged(job);
    }

    public void ClientConnected(string clientId)
    {
        lock (_lock) _clients[clientId] = _clients.GetValueOrDefault(clientId) + 1;
    }

    public void ClientDisconnected(string clientId)
    {
        lock (_lock)
        {
            int left = _clients.GetValueOrDefault(clientId) - 1;
            if (left > 0) _clients[clientId] = left;
            else _clients.Remove(clientId);
        }
    }

    internal async Task<string?> AskAsync(Job job, string kind, string text, IReadOnlyList<string> choices, CancellationToken cancellation)
    {
        if (job.Request.ClientId is null) return null;
        TaskCompletionSource<string?> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            job.Prompt = new JobPrompt(Guid.NewGuid().ToString("N"), kind, text, choices);
            job.Answer = answer;
        }
        _ = Logger.LogI($"Waiting for an answer from {job.Request.Origin}: {kind}");
        NotifyChanged(job);
        try
        {
            Stopwatch waited = Stopwatch.StartNew();
            Stopwatch disconnected = new();
            while (true)
            {
                bool connected;
                lock (_lock) connected = job.Request.ClientId is string client && _clients.ContainsKey(client);
                if (connected) disconnected.Reset();
                else disconnected.Start();
                TimeSpan left = PromptTimeout - waited.Elapsed;
                if (!connected && ReconnectTimeout - disconnected.Elapsed < left) left = ReconnectTimeout - disconnected.Elapsed;
                if (left <= TimeSpan.Zero)
                {
                    _ = Logger.LogW(connected ? "No answer in time" : "The client that was asked is gone");
                    return null;
                }
                // Wakes up regularly to notice a lost connection.
                TimeSpan step = left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1);
                Task finished = await Task.WhenAny(answer.Task, Task.Delay(step, cancellation));
                if (finished == answer.Task) return await answer.Task;
                cancellation.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            lock (_lock)
            {
                job.Prompt = null;
                job.Answer = null;
            }
            NotifyChanged(job);
        }
    }

    /// <param name="clientId">The client that asks; the open question is only shown to the one that started the job.</param>
    public JobResponse ToResponse(Job job, string? clientId, long afterSequence = 0)
    {
        lock (_lock)
        {
            JobPromptResponse? prompt = job.Prompt is not null && clientId is not null && clientId == job.Request.ClientId
                ? new JobPromptResponse(job.Prompt.Id, job.Prompt.Kind, job.Prompt.Text, job.Prompt.Choices.ToList()) : null;
            return new JobResponse(job.Id, job.Request.Kind, job.Request.Targets.ToList(), job.Request.Title, job.Request.Origin,
                job.State.ToString().ToLowerInvariant(), job.CreatedAt, job.Error, job.Prompt is not null, prompt,
                job.Tracker.Snapshot(afterSequence), job.Results.ToList());
        }
    }

    internal void NotifyChanged(Job job) => Changed?.Invoke(job);

    private async Task RunJobsAsync()
    {
        while (true)
        {
            Job? job;
            lock (_lock)
            {
                job = _jobs.FirstOrDefault(other => other.State == JobState.Queued);
                if (job is null)
                {
                    // Decided under the lock, so Enqueue either sees this job loop running or starts a new one.
                    _worker = Task.CompletedTask;
                    return;
                }
                job.State = JobState.Running;
            }
            await RunAsync(job);
        }
    }

    private async Task RunAsync(Job job)
    {
        JobScope.Enter(job.Id, job.Request.Origin);
        Stopwatch time = Stopwatch.StartNew();
        job.Tracker.Start(job.Request.Title, job.Request.TotalItems);
        NotifyChanged(job);

        JobContext context = new(this, job, job.Cancellation.Token);
        JobState state;
        string? error = null;
        try
        {
            state = await job.Run!(context) ? JobState.Succeeded : JobState.Failed;
            if (state == JobState.Failed) error = context.Error ?? "The operation failed. See the log for the reason.";
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            state = JobState.Cancelled;
        }
        catch (Exception exception)
        {
            // These are thrown for wrong input, with a message for the user; everything else may be a bug.
            bool expected = exception is ArgumentException or InvalidDataException or PlatformNotSupportedException;
            if (!expected) CrashReporting.Capture(exception);
            _ = Logger.LogE($"{job.Request.Kind} failed: {exception}");
            state = JobState.Failed;
            error = context.Error ?? (expected || exception is IOException or UnauthorizedAccessException or InvalidOperationException
                ? exception.Message : $"The operation failed ({exception.GetType().Name}).");
        }

        job.Tracker.Finish(state == JobState.Succeeded, state == JobState.Cancelled ? "Cancelled" : error);
        string result = $"Job {state.ToString().ToLowerInvariant()} after {time.Elapsed.TotalSeconds:0.0} s";
        _ = state == JobState.Failed ? Logger.LogE($"{result}: {error}") : Logger.LogI(result);
        lock (_lock) Finish(job, state, error);
        NotifyChanged(job);
    }

    private static void Finish(Job job, JobState state, string? error)
    {
        job.State = state;
        job.Error = error;
        job.Run = null;
        job.Complete();
    }

    /// <summary>Accepts no new jobs and drops the waiting ones; the running one goes on.</summary>
    public void StopAccepting()
    {
        Job[] waiting;
        lock (_lock)
        {
            _stopping = true;
            waiting = _jobs.Where(job => job.State == JobState.Queued).ToArray();
        }
        foreach (Job job in waiting) Cancel(job.Id, "daemon stop");
    }

    /// <summary>Accepts no new jobs, drops the waiting ones and cancels the running one, then waits for its end.</summary>
    public async Task StopAsync()
    {
        Job[] open;
        Task worker;
        lock (_lock)
        {
            _stopping = true;
            open = _jobs.Where(job => !job.IsFinished).ToArray();
            worker = _worker;
        }
        // Installers ignore cancellation once they run, so waiting lets them finish.
        foreach (Job job in open.Reverse()) Cancel(job.Id, "daemon stop");
        await worker;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

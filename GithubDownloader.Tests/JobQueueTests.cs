using GithubDownloader.Core.History;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Operations;
using GithubDownloader.Daemon.Services;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class JobQueueTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static JobRequest Request(string target, string origin = "web", string? client = null) =>
        new("update", [target], "Updating " + target, origin, client, 1);

    [Fact]
    public async Task JobsRunOneAtATimeInOrder()
    {
        await using JobQueue queue = new();
        List<string> order = [];
        int running = 0;
        Job[] jobs = Enumerable.Range(0, 5).Select(index => queue.Enqueue(Request("repo" + index), async context =>
        {
            Assert.Equal(1, Interlocked.Increment(ref running));
            await Task.Delay(10, context.Cancellation);
            order.Add("repo" + index);
            Interlocked.Decrement(ref running);
            return true;
        })).ToArray();
        await Task.WhenAll(jobs.Select(job => job.Completion)).WaitAsync(Limit);

        Assert.Equal(["repo0", "repo1", "repo2", "repo3", "repo4"], order);
        Assert.All(jobs, job => Assert.Equal(JobState.Succeeded, job.State));
        Assert.True(queue.IsIdle);

        // The worker ended with the last job; a later one starts it again.
        Job later = queue.Enqueue(Request("repo0"), _ => Task.FromResult(true));
        await later.Completion.WaitAsync(Limit);
        Assert.NotEqual(jobs[0].Id, later.Id);
    }

    [Fact]
    public async Task TheSameRequestJoinsTheUnfinishedJob()
    {
        await using JobQueue queue = new();
        TaskCompletionSource<bool> release = new();
        Job first = queue.Enqueue(Request("a"), _ => release.Task);
        Assert.Same(first, queue.Enqueue(Request("a", "cli"), _ => throw new Exception("Must not run.")));
        Assert.NotSame(first, queue.Enqueue(Request("b"), _ => Task.FromResult(true)));
        Assert.Equal(2, queue.Jobs.Count);
        release.SetResult(true);
        await first.Completion.WaitAsync(Limit);
    }

    [Fact]
    public async Task AnyoneCanCancelRunningAndWaitingJobs()
    {
        await using JobQueue queue = new();
        TaskCompletionSource started = new();
        Job running = queue.Enqueue(Request("a"), async context =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, context.Cancellation);
            return true;
        });
        Job waiting = queue.Enqueue(Request("b"), _ => throw new Exception("Must not run."));
        Job last = queue.Enqueue(Request("c"), _ => Task.FromResult(true));
        await started.Task.WaitAsync(Limit);

        Assert.True(queue.Cancel(waiting.Id, "cli"));
        Assert.True(waiting.Completion.IsCompleted);
        Assert.True(queue.Cancel(running.Id, "desktop"));
        await last.Completion.WaitAsync(Limit);

        Assert.Equal(JobState.Cancelled, running.State);
        Assert.Equal(JobState.Cancelled, waiting.State);
        Assert.Equal(JobState.Succeeded, last.State);
        Assert.False(queue.Cancel(last.Id, "cli"));
    }

    [Fact]
    public async Task AFailedJobShowsItsReasonAndDoesNotStopTheQueue()
    {
        await using JobQueue queue = new();
        Job failed = queue.Enqueue(Request("a"), context => { context.Error = "Disk full"; return Task.FromResult(false); });
        Job thrown = queue.Enqueue(Request("b"), _ => throw new FormatException("internal"));
        Job good = queue.Enqueue(Request("c"), _ => Task.FromResult(true));
        await good.Completion.WaitAsync(Limit);
        Assert.Equal((JobState.Failed, "Disk full"), (failed.State, failed.Error));
        Assert.Equal((JobState.Failed, "The operation failed (FormatException)."), (thrown.State, thrown.Error));
        Assert.Equal(JobState.Succeeded, good.State);
        Assert.Null(failed.Run);
    }

    [Fact]
    public async Task OnlyTheClientThatStartedTheJobCanAnswer()
    {
        await using JobQueue queue = new();
        queue.ClientConnected("one");
        queue.ClientConnected("two");
        TaskCompletionSource<JobPrompt> asked = new();
        queue.Changed += job => { if (job.Prompt is JobPrompt open) asked.TrySetResult(open); };
        string? answer = null;
        Job job = queue.Enqueue(Request("a", client: "one"), async context =>
        {
            answer = await context.AskAsync("executable", "Which file starts the app?", ["app", "helper"]);
            return true;
        });
        JobPrompt prompt = await asked.Task.WaitAsync(Limit);

        Assert.False(queue.Answer(job.Id, prompt.Id, "two", "app"));
        Assert.False(queue.Answer(job.Id, prompt.Id, null, "app"));
        Assert.False(queue.Answer(job.Id, prompt.Id, "one", "/bin/sh"));
        Assert.True(queue.Answer(job.Id, prompt.Id, "one", "app"));
        await job.Completion.WaitAsync(Limit);
        Assert.Equal("app", answer);
        Assert.False(queue.Answer(job.Id, prompt.Id, "one", "app"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnansweredQuestionEndsAndTheNextJobStarts(bool connected)
    {
        await using JobQueue queue = new()
        {
            PromptTimeout = connected ? TimeSpan.FromMilliseconds(100) : Limit * 10,
            ReconnectTimeout = connected ? Limit * 10 : TimeSpan.FromMilliseconds(100)
        };
        if (connected) queue.ClientConnected("one");
        string? answer = "not asked";
        Job asking = queue.Enqueue(Request("a", client: "one"), async context =>
        {
            answer = await context.AskAsync("executable", "Which?", ["app"]);
            return true;
        });
        Job next = queue.Enqueue(Request("b"), _ => Task.FromResult(true));
        await next.Completion.WaitAsync(Limit);
        Assert.Null(answer);
        Assert.Equal(JobState.Succeeded, asking.State);
    }

    [Fact]
    public async Task StoppingCancelsJobsButWaitsForAnInstallerThatCannotBeInterrupted()
    {
        JobQueue queue = new();
        TaskCompletionSource started = new();
        TaskCompletionSource<bool> installer = new();
        Job running = queue.Enqueue(Request("a"), _ => { started.SetResult(); return installer.Task; });
        Job waiting = queue.Enqueue(Request("b"), _ => throw new Exception("Must not run."));
        await started.Task.WaitAsync(Limit);

        Task stop = queue.StopAsync();
        await Task.Delay(50);
        Assert.False(stop.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => queue.Enqueue(Request("c"), _ => Task.FromResult(true)));
        installer.SetResult(true);
        await stop.WaitAsync(Limit);
        Assert.Equal(JobState.Succeeded, running.State);
        Assert.Equal(JobState.Cancelled, waiting.State);
    }

    [Fact]
    public async Task LogLinesAndHistoryNameTheirOwnJob()
    {
        await using JobQueue queue = new();
        Dictionary<string, string?> prefixes = [];
        Guid history = Guid.Empty;
        Job job = queue.Enqueue(Request("a", "desktop"), async _ =>
        {
            await Task.Yield();
            prefixes["job"] = JobScope.LogPrefix;
            using HistoryScope scope = OperationHistory.Store.Begin(HistoryAction.Update);
            history = scope.Id;
            scope.Complete();
            return true;
        });
        await job.Completion.WaitAsync(Limit);

        Assert.Equal($"[job {job.Id} desktop]", prefixes["job"]);
        Assert.Null(JobScope.LogPrefix);
        Assert.Equal(job.Id, OperationHistory.Store.Query(new(IncludeSteps: true)).Entries.Single(entry => entry.Id == history).JobId);
    }
}

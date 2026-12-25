using GithubDownloader.Core.Operations;
using GithubDownloader.Core.Downloads;
using System.Text.Json;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Services;
using Xunit;
using TransferProgress = GithubDownloader.Core.Downloads.DownloadProgress;

namespace GithubDownloader.Tests;

public sealed class WebTransferProgressTests
{
    [Fact]
    public void WebSnapshotExposesMeasurementsAndResetsBetweenPhasesAndOperations()
    {
        OperationTracker tracker = new();
        tracker.Start("Download", 2);
        tracker.SetOperationProgress(new GithubDownloader.Core.Operations.OperationProgress(GithubDownloader.Core.Operations.OperationPhase.Download, null, StartsItem: true));
        TransferProgress transfer = new(125_000_000, 500_000_000, 8_200_000, TimeSpan.FromSeconds(46));
        tracker.SetTransferProgress(transfer);
        OperationProgressResponse snapshot = tracker.Snapshot();
        Assert.Equal(transfer, snapshot.Transfer);
        Assert.Equal(12.5, snapshot.Percent);
        Assert.DoesNotContain(snapshot.Logs, entry => entry.Message.Contains("MB/s"));
        string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"downloadedBytes\":125000000", json);
        Assert.Contains("\"displayText\":", json);

        tracker.Log("Extracting archive");
        Assert.Null(tracker.Snapshot().Transfer);
        int logCount = tracker.Snapshot().Logs.Count;
        tracker.SetOperationProgress(new GithubDownloader.Core.Operations.OperationProgress(GithubDownloader.Core.Operations.OperationPhase.Extraction, 35));
        Assert.Equal("Extracting: 35%", tracker.Snapshot().Status);
        Assert.Equal(17.5, tracker.Snapshot().Percent);
        Assert.Equal(logCount, tracker.Snapshot().Logs.Count);
        tracker.SetOperationProgress(new GithubDownloader.Core.Operations.OperationProgress(GithubDownloader.Core.Operations.OperationPhase.Download, null, StartsItem: true));
        tracker.SetTransferProgress(new TransferProgress(1000, null, 500, null));
        Assert.True(tracker.Snapshot().Indeterminate);
        Assert.Null(tracker.Snapshot().Percent);
        tracker.Finish(false);
        Assert.Null(tracker.Snapshot().Transfer);
        tracker.Start("Retry", 1);
        Assert.Null(tracker.Snapshot().Transfer);
        Assert.Null(tracker.Snapshot().Percent);
    }
}

[Collection("Repository dragging")]
public sealed class DesktopJobPresentationTests(RepositoryDragApplication application)
{
    private readonly List<JobResponse> _jobs = [];
    private readonly DownloadStatusViewModel _model = new();

    private Task RunAsync(Action test) => application.Dispatch(() =>
    {
        test();
        return Task.CompletedTask;
    }, CancellationToken.None);

    /// <summary>Changes a job like an event would.</summary>
    private JobResponse Change(string id, string state, OperationTracker tracker, string? error = null, string origin = "desktop")
    {
        JobResponse job = new(id, JobKinds.Update, [], "Update " + id, origin, state, DateTime.UtcNow, error, false, null, tracker.Snapshot(), []);
        int index = _jobs.FindIndex(other => other.Id == id);
        if (index < 0) _jobs.Add(job);
        else _jobs[index] = job;
        _model.Update(_jobs, job);
        return job;
    }

    private static OperationTracker Started()
    {
        OperationTracker tracker = new();
        tracker.Start("Update", 1);
        return tracker;
    }

    [Fact]
    public async Task ExtractionPercentagesUpdateTheBarWithoutAddingLogRows() => await RunAsync(() =>
    {
        OperationTracker tracker = Started();
        tracker.Log("Extracting application");
        Change("a", JobStates.Running, tracker);
        int rows = _model.Logs.Count;
        for (int percent = 0; percent <= 100; percent += 10)
        {
            tracker.SetOperationProgress(new OperationProgress(OperationPhase.Extraction, percent));
            Change("a", JobStates.Running, tracker);
        }
        Assert.Equal(100, _model.Percent);
        Assert.Equal("Extracting: 100%", _model.ProgressText);
        Assert.Equal("Extracting application", _model.StatusText);
        Assert.Equal(rows, _model.Logs.Count);
        Assert.Equal("Update a", _model.Title);
    });

    [Fact]
    public async Task MeasurementsAreShownWithoutAddingLogsAndClearBetweenFiles() => await RunAsync(() =>
    {
        OperationTracker tracker = Started();
        tracker.Log("Downloading first file");
        TransferProgress transfer = new(125_000_000, 500_000_000, 8_200_000, TimeSpan.FromSeconds(46));
        tracker.SetTransferProgress(transfer);
        Change("a", JobStates.Running, tracker);
        Assert.Equal(25, _model.Percent);
        Assert.Equal(transfer.DisplayText, _model.ProgressText);
        int rows = _model.Logs.Count;
        tracker.SetTransferProgress(transfer);
        Change("a", JobStates.Running, tracker);
        Assert.Equal(rows, _model.Logs.Count);

        tracker.Log("Extracting first file");
        Change("a", JobStates.Running, tracker);
        Assert.Equal("", _model.ProgressText);
        tracker.SetTransferProgress(new TransferProgress(1000, null, 500, null));
        Change("a", JobStates.Running, tracker);
        Assert.True(_model.IsIndeterminate);
        Assert.Contains("unknown size", _model.ProgressText);
    });

    [Fact]
    public async Task AFailureStaysVisibleWhileTheNextJobRunsAndUntilANewOneStartsLater() => await RunAsync(() =>
    {
        const string reason = "The application-menu entry was changed or belongs to another application.";
        OperationTracker first = Started();
        OperationTracker second = Started();
        Change("a", JobStates.Running, first);
        Change("b", JobStates.Queued, second);
        Assert.Equal("b", Assert.Single(_model.Waiting).Id);
        first.Log(reason, "error");
        first.Finish(false);
        Change("a", JobStates.Failed, first, reason);
        Change("b", JobStates.Running, second);
        Assert.Empty(_model.Waiting);
        Assert.Contains(_model.Logs, entry => entry.Level == "error" && entry.Message.Contains(reason));
        second.Finish(true);
        Change("b", JobStates.Succeeded, second);
        Assert.False(_model.IsUpdating);
        Assert.Equal("a", _model.FailedJobId);
        Assert.Contains("a", _model.FailureText);
        string? opened = null;
        _model.LogRequested += id => opened = id;
        _model.OpenLog();
        Assert.Equal("a", opened);

        Change("c", JobStates.Running, Started());
        Assert.Null(_model.FailedJobId);
        Assert.DoesNotContain(_model.Logs, entry => entry.Message.Contains(reason));
    });

    [Fact]
    public async Task CancelIsSentOnceAndForTheChosenJob() => await RunAsync(() =>
    {
        List<string> cancelled = [];
        _model.CancelRequested += cancelled.Add;
        Change("a", JobStates.Running, Started());
        Change("b", JobStates.Queued, Started());
        Assert.True(_model.CanCancel);
        _model.Cancel("b");
        Assert.True(_model.CanCancel);
        _model.Cancel();
        _model.Cancel();
        Assert.False(_model.CanCancel);
        Assert.Equal(new[] { "b", "a" }, cancelled);
        // The daemon could not be asked.
        _model.CancelFailed("a");
        Assert.True(_model.CanCancel);
        Change("b", JobStates.Cancelled, Started());
        Change("a", JobStates.Cancelled, Started());
        Assert.False(_model.IsUpdating);
        Assert.False(_model.IsIndeterminate);
        Assert.False(_model.HasFailed);
    });
}

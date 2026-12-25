using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Desktop.Models;
using GithubDownloader.Desktop.Services;
using LoggerLib;

namespace GithubDownloader.Desktop.ViewModels;

public sealed record WaitingJob(string Id, string Title);

/// <summary>
/// Shows the daemon's jobs, no matter which interface started them. The log goes on from job to job until none is
/// left, so the reason why one failed stays visible while the next one runs.
/// </summary>
public class DownloadStatusViewModel : ViewModelBase
{
    private const int MaxLogs = 1000;

    private readonly Dictionary<string, long> _shownLines = [];
    private readonly HashSet<string> _cancelled = [];
    private JobResponse? _job;
    private DownloadStatus? _downloadStatus;

    /// <summary>Raised with the ID of the job the user wants to cancel.</summary>
    public event Action<string>? CancelRequested;
    /// <summary>Raised with the ID of the job whose log the user wants to read.</summary>
    public event Action<string>? LogRequested;

    public string Title => _job?.Title ?? "Download Status";
    public string StatusText { get; private set; } = "Nothing is running.";
    public string ProgressText { get; private set; } = "";
    public double? Percent { get; private set; }
    public bool IsIndeterminate => IsUpdating && Percent is null;
    public ObservableCollection<DownloadLogEntry> Logs { get; } = [];
    public ObservableCollection<WaitingJob> Waiting { get; } = [];
    public bool HasWaiting => Waiting.Count > 0;

    /// <summary>True while any job runs or waits.</summary>
    public bool IsUpdating { get; private set; }
    public bool CanCancel => _job is not null && DaemonSession.IsOpen(_job) && !_cancelled.Contains(_job.Id);

    /// <summary>The last job that failed since the log was cleared.</summary>
    public string? FailedJobId { get; private set; }
    public bool HasFailed => FailedJobId is not null;
    public string FailureText => FailedJobId is null ? "" : $"Job {FailedJobId} failed.";

    /// <param name="jobs">All known jobs, oldest first.</param>
    /// <param name="changed">The one that changed.</param>
    internal void Update(IReadOnlyList<JobResponse> jobs, JobResponse changed)
    {
        bool updating = jobs.Any(DaemonSession.IsOpen);
        if (!IsUpdating && !_shownLines.ContainsKey(changed.Id) && DaemonSession.IsOpen(changed)) Reset();
        IsUpdating = updating;

        AddLines(changed);
        if (changed.State == JobStates.Failed) FailedJobId = changed.Id;

        JobResponse? running = jobs.FirstOrDefault(job => job.State == JobStates.Running);
        JobResponse? shown = running ?? jobs.FirstOrDefault(DaemonSession.IsOpen) ?? jobs.LastOrDefault(job => _shownLines.ContainsKey(job.Id));
        if (shown is not null) ShowProgress(shown);
        WaitingJob[] waiting = jobs.Where(job => job.State == JobStates.Queued && job.Id != shown?.Id).Select(job => new WaitingJob(job.Id, job.Title)).ToArray();
        if (!waiting.SequenceEqual(Waiting))
        {
            Waiting.Clear();
            foreach (WaitingJob job in waiting) Waiting.Add(job);
        }
        // Every property depends on the jobs.
        OnPropertyChanged(string.Empty);
        if (_downloadStatus is not null) _downloadStatus.Title = Title;

        if (!updating && FailedJobId is null && changed.State == JobStates.Succeeded) CloseDialog();
    }

    private void Reset()
    {
        Logs.Clear();
        _shownLines.Clear();
        _cancelled.Clear();
        FailedJobId = null;
    }

    private void AddLines(JobResponse job)
    {
        long shown = _shownLines.GetValueOrDefault(job.Id);
        foreach (OperationLogEntry entry in job.Progress.Logs.Where(entry => entry.Sequence > shown))
        {
            shown = entry.Sequence;
            Add(entry.Message, entry.Level, entry.Timestamp.ToLocalTime());
        }
        _shownLines[job.Id] = shown;
    }

    private void Add(string message, string level, DateTime time)
    {
        Logs.Add(new DownloadLogEntry { Timestamp = time, Message = message, Level = level });
        while (Logs.Count > MaxLogs) Logs.RemoveAt(0);
    }

    private void ShowProgress(JobResponse job)
    {
        _job = job;
        OperationProgressResponse progress = job.Progress;
        string lastLine = progress.Logs.Count > 0 ? progress.Logs[^1].Message : job.Title;
        StatusText = job.State == JobStates.Queued ? $"Waiting: {job.Title}" : lastLine;
        Percent = job.State == JobStates.Queued || progress.Indeterminate ? null : progress.Percent;
        ProgressText = job switch
        {
            { WaitingForInput: true, Prompt: null } => $"Waiting for an answer in the {OriginName(job.Origin)}.",
            { State: not JobStates.Running } => "",
            { Progress.Transfer: { } transfer } => transfer.DisplayText,
            // A percentage is not part of the log.
            _ when progress.Status != lastLine && progress.Status != "Starting..." => progress.Status,
            _ => ""
        };
    }

    private static string OriginName(string origin) => origin switch
    {
        "web" => "web UI",
        "cli" => "terminal",
        _ => "desktop app"
    };

    public void Cancel()
    {
        if (CanCancel) Cancel(_job!.Id);
    }

    public void Cancel(string id)
    {
        if (!_cancelled.Add(id)) return;
        if (id == _job?.Id) Add("Cancelling. Any installation already in progress will finish first.", "info", DateTime.Now);
        OnPropertyChanged(nameof(CanCancel));
        CancelRequested?.Invoke(id);
    }

    /// <summary>Allows another attempt after the daemon could not be asked.</summary>
    internal void CancelFailed(string id)
    {
        _cancelled.Remove(id);
        OnPropertyChanged(nameof(CanCancel));
    }

    public void OpenLog()
    {
        if (FailedJobId is not null) LogRequested?.Invoke(FailedJobId);
    }

    /// <summary>Returns false if there is no visible window to show it with.</summary>
    public bool Show()
    {
        if (_downloadStatus is { IsVisible: true }) return true;

        Window? mainWindow = ((App)Application.Current!).MainWindow;
        if (mainWindow is not { IsVisible: true }) return false;

        _downloadStatus = new() { DataContext = this, Title = Title };
        _downloadStatus.Closed += (_, _) =>
        {
            _ = Logger.LogD("Operation status window closed");
            _downloadStatus = null;
        };
        _downloadStatus.Show(mainWindow);
        _ = Logger.LogD("Operation status window opened");
        return true;
    }

    public void CloseDialog()
    {
        _downloadStatus?.Close();
    }
}

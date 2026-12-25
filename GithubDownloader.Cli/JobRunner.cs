using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Notifications;
using LoggerLib;

namespace GithubDownloader.Cli;

/// <summary>Runs a job in the daemon and prints what it reports, as if it ran in this program.</summary>
internal static class JobRunner
{
    /// <param name="notificationTitle">Also shows the job in the desktop's notifications.</param>
    internal static async Task<JobResponse> RunAsync(DaemonClient client, StartJobRequest request, TextWriter output, TextWriter error, string? notificationTitle = null)
    {
        using CancellationTokenSource cancellation = new();
        void OnCancelKey(object? sender, ConsoleCancelEventArgs args)
        {
            // The second Ctrl+C ends this program; the daemon still finishes or cancels the job.
            if (cancellation.IsCancellationRequested) return;
            args.Cancel = true;
            error.WriteLine("Cancelling... Press Ctrl+C again to stop waiting.");
            cancellation.Cancel();
        }

        KdeOperationNotification? notification = notificationTitle is null ? null : KdeOperationNotification.Start(notificationTitle, cancellation.Cancel);
        JobPrinter printer = new(output, notification);
        JobResponse? job = null;
        Console.CancelKeyPress += OnCancelKey;
        try
        {
            job = await client.RunJobAsync(request, printer.Report, cancellation.Token);
            if (job.State == JobStates.Cancelled) output.WriteLine("Cancelled.");
            else if (job.State == JobStates.Failed)
            {
                error.WriteLine(job.Error);
                _ = Logger.LogE($"Job {job.Id} failed: {job.Error}");
            }
            return job;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKey;
            if (notification is not null) await notification.FinishAsync(job?.State == JobStates.Succeeded, job?.State == JobStates.Cancelled, job?.Error);
        }
    }
}

internal sealed class JobPrinter(TextWriter output, KdeOperationNotification? notification = null)
{
    private string _last = "";
    private bool _waitingShown;

    internal void Report(JobResponse job)
    {
        if (job.State == JobStates.Queued && !_waitingShown)
        {
            _waitingShown = true;
            output.WriteLine("Waiting for another operation to finish...");
        }
        notification?.SetRepository(job.Progress.CurrentItem);

        foreach (OperationLogEntry entry in job.Progress.Logs)
        {
            _last = entry.Message;
            // The title comes first; the result is reported at the end.
            if (entry.Sequence == 1 || entry.Level is "success" or "error") continue;
            output.WriteLine(entry.Message);
            notification?.ReportStatus(entry.Message);
        }

        // Percentages are not part of the log.
        if (job.State != JobStates.Running || job.Progress.Status == "Starting...") return;
        string current = job.Progress.Transfer?.DisplayText ?? job.Progress.Status;
        if (current.Length == 0 || current == _last) return;
        _last = current;
        output.WriteLine(current);
        if (job.Progress.Transfer is not null) notification?.ReportTransfer(job.Progress.Transfer);
        else notification?.ReportStatus(current);
    }
}

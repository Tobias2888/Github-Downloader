using System.Diagnostics;
using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Daemon.Hosting;
using LoggerLib;

namespace GithubDownloader.Daemon.Services;

/// <summary>Decides when the daemon ends: on request, when nobody needs it, or to start its updated version.</summary>
public sealed class DaemonLifetime(DaemonOptions options, JobQueue queue, EventHub events, DaemonState state, WebAccess web, IHostApplicationLifetime host) : BackgroundService
{
    /// <summary>Tells the service manager to start the daemon again.</summary>
    public const int RestartExitCode = 75;

    /// <summary>How long after the last job or request unused memory is released; longer than a client waits between two requests.</summary>
    private static readonly TimeSpan MemoryReleaseDelay = TimeSpan.FromSeconds(30);

    private readonly DateTime _programTime = ProgramTime();
    private volatile bool _restart;
    private int _requests;
    private long _lastUse = Environment.TickCount64;

    public int ExitCode { get; private set; }

    public void Stop(string origin)
    {
        _ = Logger.LogI($"Stop requested by {origin}");
        host.StopApplication();
    }

    public void RestartWhenIdle(string origin)
    {
        _ = Logger.LogI($"Restart requested by {origin}");
        _restart = true;
    }

    public async Task CountRequest(HttpContext context, RequestDelegate next)
    {
        Interlocked.Increment(ref _requests);
        try { await next(context); }
        finally
        {
            Volatile.Write(ref _lastUse, Environment.TickCount64);
            Interlocked.Decrement(ref _requests);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500));
        long nextCheck = 0;
        // The start itself also leaves memory behind, so the first release needs no job or request.
        long releasedAfterUse = -1;
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (UpdateManager.SelfUpdate.ShutdownRequested)
                {
                    await StopForInstallerAsync(stoppingToken);
                    return;
                }
                if (Environment.TickCount64 >= nextCheck)
                {
                    nextCheck = Environment.TickCount64 + 30_000;
                    web.RetryIfFailed();
                    // A package update replaces the program while it runs; its scripts must not restart a daemon that may be installing it.
                    if (!_restart && ProgramTime() is DateTime time && time != default && time != _programTime)
                    {
                        _ = Logger.LogI("The program was updated; restarting when no job is running");
                        _restart = true;
                    }
                }

                if (!queue.IsIdle)
                {
                    Volatile.Write(ref _lastUse, Environment.TickCount64);
                    continue;
                }
                if (_restart)
                {
                    _ = Logger.LogI("Restarting");
                    ExitCode = RestartExitCode;
                    host.StopApplication();
                    return;
                }
                if (options.ExitWhenIdleAfter is TimeSpan limit && Volatile.Read(ref _requests) == 0 && events.SubscriberCount == 0 && !web.IsOpen
                    && TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _lastUse)) >= limit)
                {
                    _ = Logger.LogI("No client is connected and no job is running; exiting");
                    host.StopApplication();
                    return;
                }
                long lastUse = Volatile.Read(ref _lastUse);
                if (lastUse != releasedAfterUse && TimeSpan.FromMilliseconds(Environment.TickCount64 - lastUse) >= MemoryReleaseDelay)
                {
                    releasedAfterUse = lastUse;
                    await MemoryRelease.RunAsync();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// The installer that replaces this program waits up to a minute for this process to end. The clients use the
    /// same files, so they have to end first.
    /// </summary>
    private async Task StopForInstallerAsync(CancellationToken cancellation)
    {
        _ = Logger.LogI("The installer is waiting; asking all clients to close");
        queue.StopAccepting();
        state.NotifyChanged();
        Stopwatch time = Stopwatch.StartNew();
        while ((!queue.IsIdle || events.SubscriberCount > 0) && time.Elapsed < TimeSpan.FromSeconds(40)) await Task.Delay(200, cancellation);
        // A closed connection is noticed slightly before its program has ended.
        await Task.Delay(1000, cancellation);
        host.StopApplication();
    }

    private static DateTime ProgramTime()
    {
        string path = Path.Join(AppContext.BaseDirectory, "ghd-daemon.dll");
        if (!File.Exists(path)) path = Environment.ProcessPath ?? "";
        // Missing for a moment while a package manager replaces it.
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
    }
}

/// <summary>Lets a running package installation finish before the daemon ends.</summary>
public sealed class JobQueueStopper(JobQueue queue, IHostApplicationLifetime host) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // The web server stops before the hosted services and waits for its requests, which may wait for a job.
        host.ApplicationStopping.Register(() => _ = queue.StopAsync());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => queue.StopAsync().WaitAsync(cancellationToken);
}

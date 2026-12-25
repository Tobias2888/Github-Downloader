using GithubDownloader.Core.Contracts;
using LoggerLib;

namespace GithubDownloader.Client;

/// <summary>
/// Keeps an event connection open for as long as the program runs, and starts the daemon again if it is gone.
/// The handlers are called one after another, in the order the daemon sent the events.
/// </summary>
/// <param name="onEvent">Gets a snapshot after every (re)connection, then each change.</param>
/// <param name="onUnavailable">Gets the reason, once per connection loss, if the daemon cannot be reached.</param>
public sealed class DaemonConnection(DaemonClient client, Func<ServerEvent, Task> onEvent, Func<DaemonUnavailableException, Task> onUnavailable) : IAsyncDisposable
{
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _stopped = new();
    private Task _worker = Task.CompletedTask;

    public void Start() => _worker = Task.Run(RunAsync);

    private async Task RunAsync()
    {
        TimeSpan delay = TimeSpan.Zero;
        string? reported = null;
        while (!_stopped.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, _stopped.Token);
                await DaemonLauncher.EnsureRunningAsync(client, _stopped.Token);
                await foreach (ServerEvent item in client.ReadEventsAsync(_stopped.Token))
                {
                    if (item.Name == EventNames.Snapshot)
                    {
                        delay = TimeSpan.Zero;
                        reported = null;
                    }
                    await onEvent(item);
                }
                _ = Logger.LogI("The daemon closed the connection; reconnecting");
                delay = TimeSpan.FromMilliseconds(200);
            }
            catch (OperationCanceledException) when (_stopped.IsCancellationRequested) { return; }
            catch (DaemonUnavailableException exception)
            {
                if (reported != exception.Message)
                {
                    reported = exception.Message;
                    _ = Logger.LogW($"The daemon is not available: {exception.Message}");
                    await onUnavailable(exception);
                }
                delay = Longer(delay);
            }
            catch (Exception exception)
            {
                // A client that stopped listening would show old data without anyone noticing.
                _ = Logger.LogE($"The connection to the daemon failed: {exception}");
                delay = Longer(delay);
            }
        }
    }

    private static TimeSpan Longer(TimeSpan delay)
    {
        TimeSpan next = delay < TimeSpan.FromMilliseconds(500) ? TimeSpan.FromMilliseconds(500) : delay * 2;
        return next < MaxDelay ? next : MaxDelay;
    }

    public async ValueTask DisposeAsync()
    {
        await _stopped.CancelAsync();
        await _worker;
        _stopped.Dispose();
    }
}

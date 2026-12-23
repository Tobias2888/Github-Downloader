using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/events")]
public sealed class EventsController(EventHub events, IHostApplicationLifetime lifetime) : ControllerBase
{
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);

    /// <summary>Server-sent events: first a snapshot of everything, then every change.</summary>
    [HttpGet]
    public async Task Get()
    {
        using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted, lifetime.ApplicationStopping);
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-store";

        string origin = HttpContext.Origin();
        EventSubscription subscription = events.Subscribe(HttpContext.ClientId(), origin);
        try
        {
            while (true)
            {
                using CancellationTokenSource keepAlive = CancellationTokenSource.CreateLinkedTokenSource(ended.Token);
                keepAlive.CancelAfter(KeepAliveInterval);
                bool more;
                try
                {
                    more = await subscription.Events.WaitToReadAsync(keepAlive.Token);
                }
                catch (OperationCanceledException) when (!ended.IsCancellationRequested)
                {
                    // Writing is the only way to notice that a client is gone.
                    await Response.WriteAsync(": \n\n", ended.Token);
                    continue;
                }
                if (!more) return;
                while (subscription.Events.TryRead(out DaemonEvent? item))
                    await Response.WriteAsync($"event: {item.Name}\ndata: {item.Json}\n\n", ended.Token);
                await Response.Body.FlushAsync(ended.Token);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException) { }
        finally
        {
            events.Unsubscribe(subscription, origin);
        }
    }
}

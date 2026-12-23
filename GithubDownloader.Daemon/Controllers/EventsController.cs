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
            // Not a wait with a time limit: that would throw, and log, an exception for each interval without events.
            Task keepAlive = Task.Delay(KeepAliveInterval, ended.Token);
            while (true)
            {
                Task<bool> more = subscription.Events.WaitToReadAsync(ended.Token).AsTask();
                while (await Task.WhenAny(more, keepAlive) != more)
                {
                    // Writing is the only way to notice that a client is gone.
                    await Response.WriteAsync(": \n\n", ended.Token);
                    keepAlive = Task.Delay(KeepAliveInterval, ended.Token);
                }
                if (!await more) return;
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

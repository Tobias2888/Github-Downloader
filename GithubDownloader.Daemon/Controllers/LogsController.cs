using System.Text.Json;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

/// <summary>The daemon's own log.</summary>
[ApiController]
[Route("api/logs")]
public sealed class LogsController(IHostApplicationLifetime lifetime) : ControllerBase
{
    private static readonly TimeSpan FollowInterval = TimeSpan.FromMilliseconds(500);

    /// <param name="job">Only lines of this job.</param>
    /// <param name="level">Only lines of at least this level: info, warning or error.</param>
    /// <param name="limit">At most this many of the newest entries.</param>
    [HttpGet]
    [Produces("application/json")]
    public LogResponse Get(string? job = null, string? level = null, int limit = 500) =>
        new(LogReader.ReadLast(job, LogReader.ParseLevel(level), Math.Clamp(limit, 1, 5000)));

    /// <summary>Server-sent events: the newest entries, then every new one.</summary>
    [HttpGet("follow")]
    public async Task Follow(string? job = null, string? level = null, int limit = 100)
    {
        LogFollower follower = new(job, LogReader.ParseLevel(level));
        using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted, lifetime.ApplicationStopping);
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-store";
        try
        {
            List<LogEntryResponse> entries = follower.Start(Math.Clamp(limit, 1, 5000));
            while (true)
            {
                foreach (LogEntryResponse entry in entries)
                    await Response.WriteAsync($"event: log\ndata: {JsonSerializer.Serialize(entry, ContractJson.Options)}\n\n", ended.Token);
                await Response.Body.FlushAsync(ended.Token);
                await Task.Delay(FollowInterval, ended.Token);
                entries = follower.ReadNew();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException) { }
    }
}

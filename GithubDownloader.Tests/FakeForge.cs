using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GithubDownloader.Tests;

/// <summary>A web server on this computer that answers like a self-hosted GitLab, Gitea or Forgejo.</summary>
internal sealed class FakeForge : IDisposable
{
    internal sealed record Answer(string Body = "", int Status = 200, string Type = "application/json", string? Redirect = null);

    private readonly HttpListener _listener = new();

    public string Url { get; }

    /// <summary>Answers by path and query, exactly as they were sent.</summary>
    public ConcurrentDictionary<string, Answer> Answers { get; } = new();

    public ConcurrentQueue<(string Path, string? Authorization)> Requests { get; } = new();

    private int _compressed;
    /// <summary>How many answers were requested compressed.</summary>
    public int Compressed => _compressed;

    /// <summary>If set, API requests without this token are refused like those for a private project.</summary>
    public string? RequiredToken { get; init; }

    public FakeForge()
    {
        using (TcpListener free = new(IPAddress.Loopback, 0))
        {
            free.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException) { return; }
            string path = context.Request.RawUrl!;
            string? authorization = context.Request.Headers["Authorization"];
            Requests.Enqueue((path, authorization));
            Answer answer = Answers.TryGetValue(path, out Answer? found) && (RequiredToken is null || authorization == "Bearer " + RequiredToken || path.Contains("/version"))
                ? found : new Answer("{\"message\":\"404 Not Found\"}", 404);
            context.Response.StatusCode = answer.Redirect is null ? answer.Status : 302;
            if (answer.Redirect is not null) context.Response.RedirectLocation = answer.Redirect;
            context.Response.ContentType = answer.Type;
            byte[] body = Encoding.UTF8.GetBytes(answer.Body);
            if (context.Request.Headers["Accept-Encoding"]?.Contains("gzip") == true)
            {
                using MemoryStream compressed = new();
                using (GZipStream gzip = new(compressed, CompressionLevel.Fastest)) gzip.Write(body);
                body = compressed.ToArray();
                context.Response.AddHeader("Content-Encoding", "gzip");
                Interlocked.Increment(ref _compressed);
            }
            try
            {
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
            catch (HttpListenerException) { }
        }
    }

    public void AddGitLab(string path, string releases)
    {
        string project = $"/api/v4/projects/{Uri.EscapeDataString(path)}";
        Answers["/api/v4/version"] = new Answer("{\"message\":\"401 Unauthorized\"}", 401);
        Answers[project] = new Answer($$"""{"path_with_namespace":"{{path}}","description":"From GitLab","web_url":"{{Url}}/{{path}}"}""");
        Answers[project + "/releases?per_page=100"] = new Answer(releases);
    }

    /// <param name="version">Forgejo also answers at an address of its own.</param>
    public void AddGitea(string path, string releases, bool forgejo = false)
    {
        Answers["/api/v1/version"] = new Answer("{\"version\":\"1.25.0\"}");
        if (forgejo) Answers["/api/forgejo/v1/version"] = new Answer("{\"version\":\"13.0.0+gitea-1.22.0\"}");
        Answers[$"/api/v1/repos/{path}"] = new Answer($$"""{"full_name":"{{path}}","description":"From Gitea","html_url":"{{Url}}/{{path}}"}""");
        Answers[$"/api/v1/repos/{path}/releases?limit=100"] = new Answer(releases);
    }

    public void Dispose() => _listener.Close();
}

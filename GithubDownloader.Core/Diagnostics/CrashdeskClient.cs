using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace GithubDownloader.Core.Diagnostics;

/// <summary>What Crashdesk did with something sent to it.</summary>
public enum SendResult
{
    /// <summary>Stored (204).</summary>
    Stored,
    /// <summary>Refused for good (400, 404, 413, 422): sending it again cannot help.</summary>
    Refused,
    /// <summary>Not now (429, 503, network error, timeout): try again later.</summary>
    Later
}

/// <summary>Posts crash reports and log lines to a Crashdesk app address (…/v1/apps/&lt;key&gt;).</summary>
internal static class CrashdeskClient
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        HttpClient client = new() { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GitHub-Downloader", AppInfo.Version));
        return client;
    }

    internal static Task<SendResult> SendCrashAsync(string server, string json, CancellationToken cancellationToken) =>
        PostAsync($"{server}/crash", json, cancellationToken);

    internal static Task<SendResult> SendLogsAsync(string server, string json, CancellationToken cancellationToken) =>
        PostAsync($"{server}/logs", json, cancellationToken);

    /// <summary>A whole log file (UTF-8 text, at most 2 MB); its facts go in the query string.</summary>
    internal static Task<SendResult> SendLogFileAsync(string server, byte[] text, string name, string system, string installId,
        CancellationToken cancellationToken)
    {
        string query = $"version={Uri.EscapeDataString(AppInfo.Version)}&system={Uri.EscapeDataString(system)}" +
                       $"&install={Uri.EscapeDataString(installId)}&name={Uri.EscapeDataString(name)}";
        ByteArrayContent content = new(text);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        return PostAsync($"{server}/logfile?{query}", content, cancellationToken);
    }

    private static Task<SendResult> PostAsync(string address, string json, CancellationToken cancellationToken) =>
        PostAsync(address, new StringContent(json, Encoding.UTF8, "application/json"), cancellationToken);

    private static async Task<SendResult> PostAsync(string address, HttpContent body, CancellationToken cancellationToken)
    {
        try
        {
            using HttpContent content = body;
            using HttpResponseMessage response = await Http.PostAsync(address, content, cancellationToken).ConfigureAwait(false);
            return Classify(response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return SendResult.Later;
        }
    }

    internal static SendResult Classify(HttpStatusCode status) => (int)status switch
    {
        >= 200 and < 300 => SendResult.Stored,
        400 or 404 or 413 or 422 => SendResult.Refused,
        _ => SendResult.Later
    };
}

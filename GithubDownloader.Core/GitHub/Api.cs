using GithubDownloader.Core.Downloads;
using System.Diagnostics;
using System.Net.Http.Headers;
using FileLib;
using LoggerLib;

namespace GithubDownloader.Core.GitHub;

public static class Api
{
    /// <summary>How long a download may receive nothing before it fails. A slow download may take as long as it needs.</summary>
    internal static readonly TimeSpan InactivityTimeout = TimeSpan.FromSeconds(60);

    private static readonly HttpClient Client = CreateClient(TimeSpan.FromSeconds(30));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        HttpClient client = new()
        {
            Timeout = timeout,
        };

        // GitHub requires a User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Github-Downloader/{AppInfo.Version}");
        return client;
    }

    /// <summary>
    /// Every request gets the token here, so that an imported or changed address cannot send it to another server.
    /// The handler drops it by itself when GitHub redirects a download.
    /// </summary>
    private static void Authorize(HttpRequestMessage request, string token)
    {
        if (string.IsNullOrEmpty(token)) return;
        if (GitHubAddress.MayReceiveToken(request.RequestUri))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        else _ = Logger.LogW("The access token was not sent: the address is not GitHub's API");
    }

    public static Task<HttpResponseMessage?> GetRequest(string url, string token = "") =>
        GetRequest(Client, url, token);

    internal static async Task<HttpResponseMessage?> GetRequest(HttpClient client, string url, string token = "",
        CancellationToken cancellationToken = default)
    {
        const int attempts = 2;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                Authorize(request, token);

                HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (attempt < attempts && (response.StatusCode == System.Net.HttpStatusCode.RequestTimeout
                    || (int)response.StatusCode >= 500))
                {
                    response.Dispose();
                    _ = Logger.LogD("Retrying a temporary GitHub API failure");
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                return response;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (attempt < attempts
                && exception is OperationCanceledException or HttpRequestException)
            {
                _ = Logger.LogD("Retrying a GitHub API request after a timeout or connection failure");
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _ = Logger.LogE(exception is OperationCanceledException
                    ? "GitHub API request timed out after retry"
                    : $"GitHub API request failed ({exception.GetType().Name})");
                return null;
            }
        }
        return null;
    }

    /// <exception cref="TimeoutException">The server stopped sending data.</exception>
    public static async Task DownloadFileAsync(string url, string outputPath, string token = "", IProgress<double>? progress = null,
        Action<DownloadProgress>? transferProgress = null, CancellationToken cancellationToken = default)
    {
        // The inactivity timeout replaces the client's own, which would not cover the file itself.
        using HttpClient client = CreateClient(Timeout.InfiniteTimeSpan);
        await DownloadFileAsync(client, url, outputPath, token, progress, transferProgress, InactivityTimeout, cancellationToken);
    }

    internal static async Task DownloadFileAsync(HttpClient client, string url, string outputPath, string token, IProgress<double>? progress,
        Action<DownloadProgress>? transferProgress, TimeSpan inactivityTimeout, CancellationToken cancellationToken)
    {
        _ = Logger.LogI("Asset download started");
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            Authorize(request, token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using HttpResponseMessage response = await WithinAsync(inactivityTimeout,
                timeout => client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout), cancellationToken);
            response.EnsureSuccessStatusCode();
        
            long? totalBytes = response.Content.Headers.ContentLength;

            string outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
            Directory.CreateDirectory(outputDirectory);
            FileHelper.Create(outputPath);
            await using FileStream fs = File.OpenWrite(outputPath);
            Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        
            await CopyDownloadAsync(stream, fs, totalBytes, progress, transferProgress, cancellationToken, inactivityTimeout);
            _ = Logger.LogI("Asset download completed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = Logger.LogI("Asset download cancelled");
            throw;
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Asset download failed ({exception.GetType().Name})");
            throw;
        }
    }

    private static async Task<T> WithinAsync<T>(TimeSpan limit, Func<CancellationToken, Task<T>> run, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            return await run(timeout.Token);
        }
        catch (OperationCanceledException exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Download failed: the server sent no data for {limit.TotalSeconds:0} seconds. Try again later.", exception);
        }
    }

    internal static async Task CopyDownloadAsync(Stream source, Stream destination, long? totalBytes,
        IProgress<double>? progress = null, Action<DownloadProgress>? transferProgress = null, CancellationToken cancellationToken = default,
        TimeSpan? inactivityTimeout = null)
    {
        DownloadProgressSampler sampler = new(totalBytes, snapshot =>
        {
            transferProgress?.Invoke(snapshot);
            if (snapshot.Percent is double percent) progress?.Report(percent);
        });
        transferProgress?.Invoke(new DownloadProgress(0, totalBytes is > 0 ? totalBytes : null, 0, null));
        Stopwatch stopwatch = Stopwatch.StartNew();
        byte[] buffer = new byte[81920];
        long totalRead = 0;
        int bytesRead;
        while ((bytesRead = await WithinAsync(inactivityTimeout ?? InactivityTimeout,
            timeout => source.ReadAsync(buffer.AsMemory(), timeout).AsTask(), cancellationToken)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            totalRead += bytesRead;
            sampler.Report(totalRead, stopwatch.Elapsed);
        }
        cancellationToken.ThrowIfCancellationRequested();
        sampler.Report(totalRead, stopwatch.Elapsed, completed: true);
    }
}

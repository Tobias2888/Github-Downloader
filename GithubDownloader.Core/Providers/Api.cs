using GithubDownloader.Core.Downloads;
using System.Diagnostics;
using System.Net.Http.Headers;
using FileLib;
using LoggerLib;

namespace GithubDownloader.Core.Providers;

/// <summary>An access token together with the only server it may be sent to.</summary>
public sealed record Credential(ProviderInstance Server, string Token)
{
    // Records print every property by default.
    public override string ToString() => nameof(Credential);
}

/// <summary>A download failed for a reason worth telling the user.</summary>
public sealed class DownloadException(string message) : IOException(message);

public static class Api
{
    /// <summary>How long a download may receive nothing before it fails. A slow download may take as long as it needs.</summary>
    internal static readonly TimeSpan InactivityTimeout = TimeSpan.FromSeconds(60);

    // Lists of releases are several megabytes for some projects, and a tenth of that compressed. Downloads stay as they are.
    private static readonly HttpClient Client = CreateClient(TimeSpan.FromSeconds(30), System.Net.DecompressionMethods.All);

    private static HttpClient CreateClient(TimeSpan timeout, System.Net.DecompressionMethods decompression = System.Net.DecompressionMethods.None)
    {
        HttpClient client = new(new HttpClientHandler { AutomaticDecompression = decompression })
        {
            Timeout = timeout,
        };

        // GitHub requires a User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Github-Downloader/{AppInfo.Version}");
        return client;
    }

    /// <summary>
    /// Every request gets the token here, so that an imported or changed address cannot send it to another server.
    /// All platforms accept this header, and the handler drops it by itself on every redirect. It would not drop
    /// headers of a platform's own, such as GitLab's PRIVATE-TOKEN.
    /// </summary>
    private static void Authorize(HttpRequestMessage request, Credential? credential)
    {
        if (credential is null || credential.Token.Length == 0) return;
        if (credential.Server.MayReceiveToken(request.RequestUri))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.Token);
        else _ = Logger.LogW("The access token was not sent: it was saved for another server");
    }

    public static Task<HttpResponseMessage?> GetRequest(string url, Credential? credential = null) =>
        GetRequest(Client, url, credential);

    internal static async Task<HttpResponseMessage?> GetRequest(HttpClient client, string url, Credential? credential = null,
        CancellationToken cancellationToken = default)
    {
        const int attempts = 2;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                Authorize(request, credential);

                HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (attempt < attempts && (response.StatusCode == System.Net.HttpStatusCode.RequestTimeout
                    || (int)response.StatusCode >= 500))
                {
                    response.Dispose();
                    _ = Logger.LogD("Retrying a temporary API failure");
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
                _ = Logger.LogD("Retrying an API request after a timeout or connection failure");
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _ = Logger.LogE(exception is OperationCanceledException
                    ? "API request timed out after retry"
                    : $"API request failed ({exception.GetType().Name})");
                return null;
            }
        }
        return null;
    }

    /// <exception cref="TimeoutException">The server stopped sending data.</exception>
    public static async Task DownloadFileAsync(string url, string outputPath, Credential? credential = null, IProgress<double>? progress = null,
        Action<DownloadProgress>? transferProgress = null, CancellationToken cancellationToken = default)
    {
        // The inactivity timeout replaces the client's own, which would not cover the file itself.
        using HttpClient client = CreateClient(Timeout.InfiniteTimeSpan);
        await DownloadFileAsync(client, url, outputPath, credential, progress, transferProgress, InactivityTimeout, cancellationToken);
    }

    internal static async Task DownloadFileAsync(HttpClient client, string url, string outputPath, Credential? credential, IProgress<double>? progress,
        Action<DownloadProgress>? transferProgress, TimeSpan inactivityTimeout, CancellationToken cancellationToken)
    {
        _ = Logger.LogI("Asset download started");
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            Authorize(request, credential);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using HttpResponseMessage response = await WithinAsync(inactivityTimeout,
                timeout => client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout), cancellationToken);
            ThrowIfNoFile(response, url);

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

    /// <summary>A server that wants a login often answers with its sign-in page, which must not be saved as the file.</summary>
    /// <exception cref="DownloadException">The answer is not the requested file.</exception>
    private static void ThrowIfNoFile(HttpResponseMessage response, string url)
    {
        const string advice = "If the project is private, check the access token for this server.";
        int status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
            throw new DownloadException($"Download failed: the server answered with HTTP {status}." + (status is 401 or 403 or 404 ? $" {advice}" : " Try again later."));
        bool isPage = response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml";
        string path = Uri.TryCreate(url, UriKind.Absolute, out Uri? address) ? address.AbsolutePath : url;
        if (isPage && !path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            throw new DownloadException($"Download failed: the server sent a web page instead of the file. {advice}");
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

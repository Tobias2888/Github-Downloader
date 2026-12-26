using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Daemon;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
using LoggerLib;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Client;

/// <summary>
/// The daemon's API over its private socket or pipe. Every method throws <see cref="DaemonRequestException"/> if the
/// daemon refuses and <see cref="DaemonUnavailableException"/> if it is not there.
/// </summary>
public sealed class DaemonClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly Func<string?> _socketPath;

    /// <param name="name">The interface that sends the requests: desktop or cli.</param>
    /// <param name="socketPath">The daemon's socket, or null for the Windows pipe.</param>
    public DaemonClient(string name, string? socketPath) : this(name, () => socketPath) { }

    /// <summary>Uses the socket of the current mode, also after the mode is switched while this program runs.</summary>
    public DaemonClient(string name) : this(name, () => DefaultSocketPath) { }

    private DaemonClient(string name, Func<string?> socketPath)
    {
        _socketPath = socketPath;
        SocketsHttpHandler handler = new()
        {
            // The requests never leave this computer, so a configured proxy must not see them.
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
            ConnectCallback = (_, cancellation) => ConnectAsync(socketPath(), cancellation)
        };
        // Checking many repositories or importing takes as long as it takes; a daemon that is gone closes the connection.
        _http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/"), Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.Add(DaemonEndpoint.ClientHeader, name);
    }

    /// <summary>The socket this program should use, or null for the Windows pipe.</summary>
    public static string? DefaultSocketPath => OperatingSystem.IsWindows() ? null
        : ServerMode.IsEnabled ? DaemonEndpoint.ServerSocketPath : DaemonEndpoint.UserSocketPath;

    /// <summary>No daemon can be running; found out without the exception that connecting would cause.</summary>
    internal bool IsSocketMissing => _socketPath() is string path && !File.Exists(path);

    /// <summary>Lets this client answer the questions of the jobs it starts. Only useful while it reads events.</summary>
    public void EnableAnswers() => _http.DefaultRequestHeaders.Add(DaemonEndpoint.ClientIdHeader, Guid.NewGuid().ToString("N"));

    private static async ValueTask<Stream> ConnectAsync(string? socketPath, CancellationToken cancellation)
    {
        if (socketPath is null)
        {
            NamedPipeClientStream pipe = new(".", DaemonEndpoint.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(TimeSpan.FromSeconds(1), cancellation);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync();
                throw;
            }
        }

        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public Task<DaemonStatusResponse> GetStatusAsync(CancellationToken cancellation = default) => GetAsync<DaemonStatusResponse>("api/daemon", cancellation);
    public Task<WebAccessResponse> UpdateWebAsync(UpdateWebAccessRequest request) => SendAsync<WebAccessResponse>(HttpMethod.Patch, "api/daemon/web", request);
    public Task StopDaemonAsync() => SendAsync(HttpMethod.Post, "api/daemon/stop");
    public Task RestartDaemonAsync(CancellationToken cancellation = default) => SendAsync(HttpMethod.Post, "api/daemon/restart", null, cancellation);

    public async Task<List<RepoResponse>> GetRepositoriesAsync() => (await GetAsync<ReposListResponse>("api/repositories")).Repos;
    public Task<RepoResponse> AddRepositoryAsync(string url, ProviderKind? provider = null) =>
        SendAsync<RepoResponse>(HttpMethod.Post, "api/repositories", new AddRepoRequest(url, provider));
    public Task<RepoResponse> AddRepositoryAsync(string publisher, string name, ProviderKind? provider, string? server = null) =>
        SendAsync<RepoResponse>(HttpMethod.Post, "api/repositories/by-name", new AddRepoByNameRequest(publisher, name, provider, server));
    public Task<RepoResponse> UpdateRepositoryAsync(string id, UpdateRepoRequest request) => SendAsync<RepoResponse>(HttpMethod.Patch, RepositoryPath(id), request);
    public Task RemoveRepositoryAsync(string id) => SendAsync(HttpMethod.Delete, RepositoryPath(id));
    public Task ReorderRepositoriesAsync(IEnumerable<string> ids) => SendAsync(HttpMethod.Post, "api/repositories/order", new ReorderReposRequest(ids.ToList()));
    private static string RepositoryPath(string id) => "api/repositories/" + Uri.EscapeDataString(id);

    /// <summary>What updating or reinstalling would do, without doing it.</summary>
    public async Task<List<UpdatePreview>> PreviewUpdatesAsync(PreviewUpdatesRequest request) =>
        (await SendAsync<PreviewUpdatesResponse>(HttpMethod.Post, "api/updates/preview", request)).Repositories;

    public Task<LocalApp> UpdateLocalAppAsync(string id, UpdateLocalAppRequest request) =>
        SendAsync<LocalApp>(HttpMethod.Patch, "api/local-apps/" + Uri.EscapeDataString(id), request);
    public Task RemoveLocalAppAsync(string id) => SendAsync(HttpMethod.Delete, "api/local-apps/" + Uri.EscapeDataString(id));

    public Task<SharedSettingsResponse> UpdateSettingsAsync(UpdateSharedSettingsRequest request) => SendAsync<SharedSettingsResponse>(HttpMethod.Patch, "api/settings", request);
    public Task<PatStatusResponse> GetTokenStatusAsync() => GetAsync<PatStatusResponse>("api/settings/pat");
    /// <param name="server">The address of the server the token is for; null for GitHub.</param>
    /// <param name="provider">The server's platform; null to recognize it.</param>
    public Task SetTokenAsync(string token, string? server = null, ProviderKind? provider = null) =>
        SendAsync(HttpMethod.Post, "api/settings/pat", new SetPatRequest(token, server, provider));
    public Task RemoveTokenAsync(string? server = null) =>
        SendAsync(HttpMethod.Delete, "api/settings/pat" + (server is null ? "" : "?server=" + Uri.EscapeDataString(server)));
    public Task SetCrashReportsAsync(SetCrashReportsRequest request) => SendAsync(HttpMethod.Put, "api/settings/crash-reports", request);
    public Task ClearDataAsync() => SendAsync(HttpMethod.Post, "api/settings/clear-data");
    public Task ExportAsync(ExportConfigRequest request) => SendAsync(HttpMethod.Post, "api/config/export", request);
    public Task ImportAsync(string path) => SendAsync(HttpMethod.Post, "api/config/import", new ImportConfigRequest(path));

    /// <summary>Whether installing a package from a program without the system's password dialog needs the sudo password.</summary>
    public Task<RootStatusResponse> GetRootStatusAsync() => GetAsync<RootStatusResponse>("api/updates/rootstatus");

    public async Task<List<JobResponse>> GetJobsAsync(CancellationToken cancellation = default) => (await GetAsync<JobListResponse>("api/jobs", cancellation)).Jobs;
    public Task<JobResponse> GetJobAsync(string id) => GetAsync<JobResponse>("api/jobs/" + Uri.EscapeDataString(id));
    public Task<JobResponse> StartJobAsync(StartJobRequest request) => SendAsync<JobResponse>(HttpMethod.Post, "api/jobs", request);
    public Task CancelJobAsync(string id) => SendAsync(HttpMethod.Post, $"api/jobs/{Uri.EscapeDataString(id)}/cancel");
    public Task AnswerJobAsync(string id, string promptId, string? answer) =>
        SendAsync(HttpMethod.Post, $"api/jobs/{Uri.EscapeDataString(id)}/answer", new AnswerJobRequest(promptId, answer));

    public async Task<List<LogEntryResponse>> GetLogsAsync(string? job, string? level, int limit) =>
        (await GetAsync<LogResponse>("api/logs" + LogQuery(job, level, limit))).Entries;

    public IAsyncEnumerable<ServerEvent> FollowLogsAsync(string? job, string? level, int limit, CancellationToken cancellation) =>
        ReadStreamAsync("api/logs/follow" + LogQuery(job, level, limit), cancellation);

    private static string LogQuery(string? job, string? level, int limit) =>
        $"?limit={limit}&job={Uri.EscapeDataString(job ?? "")}&level={Uri.EscapeDataString(level ?? "")}";

    /// <summary>A snapshot of everything, then every change. Ends when the daemon stops.</summary>
    public IAsyncEnumerable<ServerEvent> ReadEventsAsync(CancellationToken cancellation) => ReadStreamAsync("api/events", cancellation);

    private async IAsyncEnumerable<ServerEvent> ReadStreamAsync(string path, [EnumeratorCancellation] CancellationToken cancellation)
    {
        using HttpResponseMessage response = await RequestAsync(HttpMethod.Get, path, null, HttpCompletionOption.ResponseHeadersRead, cancellation);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellation);
        IAsyncEnumerator<ServerEvent> events = ServerEvent.ReadAllAsync(stream, cancellation).GetAsyncEnumerator(cancellation);
        await using ConfiguredAsyncDisposable _ = events.ConfigureAwait(false);
        while (true)
        {
            try
            {
                if (!await events.MoveNextAsync()) break;
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException)
            {
                // A daemon that was killed ends the connection just as one that stopped.
                break;
            }
            yield return events.Current;
        }
    }

    /// <summary>
    /// Starts a job and follows it to its end. Cancelling asks the daemon to cancel the job; this still waits for the
    /// end, because a package that is being installed is finished first.
    /// </summary>
    /// <param name="changed">Gets each new state; its log holds only lines that were not reported before.</param>
    public async Task<JobResponse> RunJobAsync(StartJobRequest request, Action<JobResponse> changed, CancellationToken cancellation = default)
    {
        using CancellationTokenSource reading = new();
        // Connected before the job starts, so nothing it reports is missed.
        await using IAsyncEnumerator<ServerEvent> events = ReadEventsAsync(reading.Token).GetAsyncEnumerator(reading.Token);
        if (!await events.MoveNextAsync()) throw new DaemonUnavailableException("GitHub Downloader is stopping. Try again in a moment.");

        JobResponse job = await StartJobAsync(request);
        _ = Logger.LogI($"Job {job.Id} started: {job.Kind}");
        long reported = 0;
        void Report(JobResponse state)
        {
            List<OperationLogEntry> lines = state.Progress.Logs.Where(entry => entry.Sequence > reported).ToList();
            if (lines.Count > 0) reported = lines[^1].Sequence;
            changed(state with { Progress = state.Progress with { Logs = lines } });
        }

        await using CancellationTokenRegistration registration = cancellation.Register(() => _ = CancelQuietlyAsync(job.Id));
        // The request may have joined a job that has been running for a while.
        Report(job);
        while (job.State is JobStates.Queued or JobStates.Running)
        {
            if (!await events.MoveNextAsync())
            {
                throw new DaemonUnavailableException(
                    $"The connection to GitHub Downloader was lost during job {job.Id}. A package that was being installed is still finished; see: ghd history");
            }
            if (events.Current.Name != EventNames.Job) continue;
            JobResponse state = events.Current.Read<JobResponse>();
            if (state.Id != job.Id) continue;
            job = state;
            Report(job);
        }
        _ = Logger.LogI($"Job {job.Id} {job.State}");
        return job;
    }

    private async Task CancelQuietlyAsync(string id)
    {
        try { await CancelJobAsync(id); }
        catch (Exception exception) when (exception is DaemonRequestException or DaemonUnavailableException)
        {
            _ = Logger.LogI($"Job {id} was not cancelled: {exception.Message}");
        }
    }

    private Task<T> GetAsync<T>(string path, CancellationToken cancellation = default) => SendAsync<T>(HttpMethod.Get, path, null, cancellation);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null, CancellationToken cancellation = default)
    {
        using HttpResponseMessage response = await RequestAsync(method, path, body, HttpCompletionOption.ResponseContentRead, cancellation);
        return await response.Content.ReadFromJsonAsync<T>(ContractJson.Options, cancellation)
            ?? throw new DaemonRequestException(response.StatusCode, "GitHub Downloader sent an empty answer.");
    }

    private async Task SendAsync(HttpMethod method, string path, object? body = null, CancellationToken cancellation = default) =>
        (await RequestAsync(method, path, body, HttpCompletionOption.ResponseContentRead, cancellation)).Dispose();

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, object? body, HttpCompletionOption completion, CancellationToken cancellation)
    {
        using HttpRequestMessage request = new(method, path);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: ContractJson.Options);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, completion, cancellation);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            throw new DaemonUnavailableException("GitHub Downloader's background service is not running.", exception);
        }
        if (response.IsSuccessStatusCode) return response;
        using (response) throw new DaemonRequestException(response.StatusCode, await ReadErrorAsync(response, cancellation));
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        try
        {
            string text = await response.Content.ReadAsStringAsync(cancellation);
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            string? error = root.TryGetProperty("error", out JsonElement value) ? value.GetString()
                : root.TryGetProperty("title", out JsonElement title) ? title.GetString() : null;
            string? details = root.TryGetProperty("details", out JsonElement more) ? more.GetString() : null;
            if (!string.IsNullOrEmpty(error)) return string.IsNullOrEmpty(details) ? error : $"{error}. {details}";
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or IOException or HttpRequestException) { }
        return response.StatusCode == HttpStatusCode.NotFound ? "The running GitHub Downloader service does not know this request. Restart it with: ghd daemon stop"
            : $"The request failed (error {(int)response.StatusCode}). See: ghd daemon logs";
    }

    public void Dispose() => _http.Dispose();
}

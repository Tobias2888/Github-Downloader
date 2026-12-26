using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Daemon.Controllers;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Tests;

public sealed class DaemonTests
{
    private const string ClientA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ClientB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static Repo Repository(string name) => new() { Url = $"https://api.github.com/repos/{name}/releases/latest", Name = name };
    private static string Route(Repo repo) => "api/repositories/" + Uri.EscapeDataString(repo.Url);

    internal static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using HttpRequestMessage request = new(method, path) { Content = body is null ? null : JsonContent.Create(body, options: ContractJson.Options) };
        using HttpResponseMessage response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {text}");
        return typeof(T) == typeof(string) ? (T)(object)text : System.Text.Json.JsonSerializer.Deserialize<T>(text, ContractJson.Options)!;
    }

    [Fact]
    public async Task FreshDaemonOnlyListensOnItsPrivateSocketAndRunsOnce()
    {
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        using HttpClient client = daemon.Client();
        DaemonStatusResponse status = await SendAsync<DaemonStatusResponse>(client, HttpMethod.Get, "api/daemon");
        Assert.Equal("user", status.Mode);
        Assert.False(status.Web.Enabled);
        Assert.Empty(status.Web.Addresses);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(daemon.Socket));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(daemon.Socket)!));
            foreach (string path in Directory.GetFiles(Path.Combine(daemon.Data, "logs", "daemon")))
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        string cached = Path.Combine(daemon.Data, "cache", "downloading");
        await File.WriteAllTextAsync(cached, "partial");
        using Process second = daemon.Launch();
        await second.WaitForExitAsync().WaitAsync(DaemonProcess.Limit);
        Assert.Equal(3, second.ExitCode);
        Assert.True(File.Exists(cached));
        await SendAsync<HealthResponse>(client, HttpMethod.Get, "api/health");
    }

    [Fact]
    public async Task TwoClientsEditingDifferentFieldsBothPersistAndSeeEachOther()
    {
        Repo first = Repository("owner/one");
        Repo second = Repository("owner/two");
        await using DaemonProcess daemon = await new DaemonProcess(first, second).StartAsync();
        using HttpClient a = daemon.Client(ClientA, "desktop");
        using HttpClient b = daemon.Client(ClientB);
        using EventStream events = await EventStream.OpenAsync(daemon.Client(ClientB));
        SnapshotEvent snapshot = await events.NextAsync<SnapshotEvent>(EventNames.Snapshot);
        Assert.Equal(["owner/one", "owner/two"], snapshot.Repos.Select(repo => repo.Name));

        await Task.WhenAll(
            SendAsync<RepoResponse>(a, HttpMethod.Patch, Route(first), new UpdateRepoRequest(NewFileName: "renamed")),
            SendAsync<RepoResponse>(b, HttpMethod.Patch, Route(first), new UpdateRepoRequest(ExcludedFromDownloadAll: true)));
        Stopwatch time = Stopwatch.StartNew();
        await events.NextAsync<RepoResponse>(EventNames.Repo, repo => repo.NewFileName == "renamed" && repo.ExcludedFromDownloadAll);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(1), $"The change took {time.Elapsed}.");

        await SendAsync<string>(a, HttpMethod.Post, "api/repositories/order", new ReorderReposRequest([second.Url]));
        List<RepoResponse> reordered = await events.NextAsync<List<RepoResponse>>(EventNames.Repos);
        Assert.Equal(["owner/two", "owner/one"], reordered.Select(repo => repo.Name));

        await SendAsync<SharedSettingsResponse>(a, HttpMethod.Patch, "api/settings", new UpdateSharedSettingsRequest(CheckForUpdatesInterval: 42));
        Assert.Equal(42, (await events.NextAsync<SharedSettingsResponse>(EventNames.Settings)).CheckForUpdatesInterval);

        string saved = await File.ReadAllTextAsync(Path.Combine(daemon.Data, "repos.json"));
        Assert.Contains("renamed", saved);
        Assert.Contains("\"ExcludedFromDownloadAll\": true", saved);
    }

    [Fact]
    public async Task EveryClientFollowsAJobButOnlyItsStarterIsAsked()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        using HttpClient a = daemon.Client(ClientA, "desktop");
        using HttpClient b = daemon.Client(ClientB);
        using EventStream eventsA = await EventStream.OpenAsync(daemon.Client(ClientA, "desktop"));
        using EventStream eventsB = await EventStream.OpenAsync(daemon.Client(ClientB));
        await eventsB.NextAsync<SnapshotEvent>(EventNames.Snapshot);

        const string password = "known-test-password";
        string archive = daemon.CreateArchive("example.zip");
        Stopwatch time = Stopwatch.StartNew();
        JobResponse started = await SendAsync<JobResponse>(a, HttpMethod.Post, "api/jobs", new StartJobRequest(JobKinds.InstallLocal, Path: archive, Password: password));
        Assert.Equal("desktop", started.Origin);
        await eventsB.NextAsync<JobResponse>(EventNames.Job, job => job.Id == started.Id);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(1), $"The other client saw the job after {time.Elapsed}.");

        JobResponse asked = await eventsA.NextAsync<JobResponse>(EventNames.Job, job => job.Prompt is not null);
        Assert.Equal("executable", asked.Prompt!.Kind);
        JobResponse waiting = await eventsB.NextAsync<JobResponse>(EventNames.Job, job => job.WaitingForInput);
        Assert.Null(waiting.Prompt);

        // A client that joins now gets the job with its log so far.
        using (EventStream late = await EventStream.OpenAsync(daemon.Client()))
        {
            JobResponse joined = Assert.Single((await late.NextAsync<SnapshotEvent>(EventNames.Snapshot)).Jobs);
            Assert.Equal(JobStates.Running, joined.State);
            Assert.True(joined.WaitingForInput);
            Assert.NotEmpty(joined.Progress.Logs);
        }

        JobResponse again = await SendAsync<JobResponse>(b, HttpMethod.Post, "api/jobs", new StartJobRequest(JobKinds.InstallLocal, Path: archive));
        Assert.Equal(started.Id, again.Id);
        string choice = asked.Prompt.Choices.First(name => name.EndsWith("beta", StringComparison.Ordinal));
        using (HttpResponseMessage refused = await b.PostAsJsonAsync($"api/jobs/{started.Id}/answer", new AnswerJobRequest(asked.Prompt.Id, choice)))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        await SendAsync<string>(a, HttpMethod.Post, $"api/jobs/{started.Id}/answer", new AnswerJobRequest(asked.Prompt.Id, choice));

        List<LocalApp> apps = await eventsB.NextAsync<List<LocalApp>>(EventNames.LocalApps, list => list.Count == 1 && list[0].ExecutablePath.Length > 0);
        Assert.EndsWith("beta", apps[0].ExecutablePath);
        JobResponse done = await eventsB.NextAsync<JobResponse>(EventNames.Job, job => job.State == JobStates.Succeeded);
        Assert.Null(done.Error);

        LogResponse log = await SendAsync<LogResponse>(b, HttpMethod.Get, $"api/logs?job={started.Id}");
        Assert.NotEmpty(log.Entries);
        Assert.All(log.Entries, entry => Assert.Equal(started.Id, entry.JobId));
        Assert.Contains($"[job {started.Id} desktop]", daemon.LogText());
        Assert.DoesNotContain(password, daemon.LogText() + daemon.Output);
    }

    [Fact]
    public async Task ADisconnectedClientsJobGoesOnAndAnotherClientCanCancelIt()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync("--exit-when-idle=1");
        using HttpClient b = daemon.Client(ClientB);
        JobResponse job;
        using (HttpClient a = daemon.Client(ClientA, "desktop"))
        using (EventStream events = await EventStream.OpenAsync(daemon.Client(ClientA, "desktop")))
        {
            job = await SendAsync<JobResponse>(a, HttpMethod.Post, "api/jobs", new StartJobRequest(JobKinds.InstallLocal, Path: daemon.CreateArchive("example.zip")));
            await events.NextAsync<JobResponse>(EventNames.Job, item => item.WaitingForInput);
        }
        // Longer than the idle time: the waiting job keeps the daemon alive.
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Assert.Equal(JobStates.Running, (await SendAsync<JobResponse>(b, HttpMethod.Get, $"api/jobs/{job.Id}")).State);
        await SendAsync<string>(b, HttpMethod.Post, $"api/jobs/{job.Id}/cancel");

        await daemon.Process.WaitForExitAsync().WaitAsync(DaemonProcess.Limit);
        Assert.Equal(0, daemon.Process.ExitCode);
        Assert.Contains("cancelled by cli", daemon.LogText());
        Assert.Contains("No client is connected", daemon.LogText());
    }

    [Fact]
    public async Task AnUnusedDaemonStaysWhileTheWebUiIsOn()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync("--exit-when-idle=2");
        using HttpClient local = daemon.Client();
        await SendAsync<WebAccessResponse>(local, HttpMethod.Patch, "api/daemon/web", new UpdateWebAccessRequest(Enabled: true, Port: FreePort()));
        await Task.Delay(TimeSpan.FromSeconds(3.5));
        Assert.False(daemon.Process.HasExited);

        await SendAsync<WebAccessResponse>(local, HttpMethod.Patch, "api/daemon/web", new UpdateWebAccessRequest(Enabled: false));
        await daemon.Process.WaitForExitAsync().WaitAsync(DaemonProcess.Limit);
        Assert.Contains("No client is connected", daemon.LogText());
    }

    [Fact]
    public async Task WebAccessOpensMovesAndClosesThePortWithoutARestart()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        using HttpClient local = daemon.Client();
        using HttpClient browser = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = DaemonProcess.Limit };
        int port = FreePort();
        WebAccessResponse web = await SendAsync<WebAccessResponse>(local, HttpMethod.Patch, "api/daemon/web", new UpdateWebAccessRequest(Enabled: true, Port: port));
        Assert.Equal([$"http://localhost:{port}"], web.Addresses);
        await WaitForPortAsync(port, open: true);

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync($"http://127.0.0.1:{port}/api/repositories")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync($"http://127.0.0.1:{port}/api/events")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync($"http://127.0.0.1:{port}/api/daemon/stop", null)).StatusCode);
        using (HttpRequestMessage forged = new(HttpMethod.Get, $"http://127.0.0.1:{port}/api/repositories"))
        {
            forged.Headers.Add("X-Ghd-Client", "desktop");
            Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SendAsync(forged)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync($"http://127.0.0.1:{port}/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"http://127.0.0.1:{port}/login.html")).StatusCode);
        // Another account is refused without asking PAM.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsJsonAsync($"http://127.0.0.1:{port}/api/auth/login",
            new LoginRequest("ghd-no-such-user", "x"))).StatusCode);

        using (TcpListener taken = new(IPAddress.Loopback, 0))
        {
            taken.Start();
            int takenPort = ((IPEndPoint)taken.LocalEndpoint).Port;
            using HttpResponseMessage refused = await local.PatchAsJsonAsync("api/daemon/web", new UpdateWebAccessRequest(Port: takenPort));
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("already used", await refused.Content.ReadAsStringAsync());
        }
        await WaitForPortAsync(port, open: true);

        int moved = FreePort();
        await SendAsync<WebAccessResponse>(local, HttpMethod.Patch, "api/daemon/web", new UpdateWebAccessRequest(Port: moved));
        await WaitForPortAsync(moved, open: true);
        await WaitForPortAsync(port, open: false);
        await SendAsync<WebAccessResponse>(local, HttpMethod.Patch, "api/daemon/web", new UpdateWebAccessRequest(Access: "network"));
        await WaitForPortAsync(moved, open: true);
        await SendAsync<WebAccessResponse>(local, HttpMethod.Patch, "api/daemon/web", new UpdateWebAccessRequest(Enabled: false));
        await WaitForPortAsync(moved, open: false);
    }

    [Fact]
    public async Task ATakenPortIsReportedAndTheSocketStillWorks()
    {
        if (!OperatingSystem.IsLinux()) return;
        using TcpListener taken = new(IPAddress.Loopback, 0);
        taken.Start();
        int port = ((IPEndPoint)taken.LocalEndpoint).Port;
        await using DaemonProcess daemon = new();
        await File.WriteAllTextAsync(Path.Combine(daemon.Data, "daemon.json"), $"{{\"webEnabled\":true,\"port\":{port},\"access\":\"local\"}}");
        await daemon.StartAsync();
        using HttpClient client = daemon.Client();
        DaemonStatusResponse status = await SendAsync<DaemonStatusResponse>(client, HttpMethod.Get, "api/daemon");
        Assert.True(status.Web.Enabled);
        Assert.Empty(status.Web.Addresses);
        Assert.Contains("already used", status.Web.Error);
    }

    [Fact]
    public async Task ExportCanBeImportedAgainOnAComputerWithoutTheDesktopApp()
    {
        await using DaemonProcess daemon = await new DaemonProcess(Repository("owner/one")).StartAsync();
        using HttpClient client = daemon.Client();
        await SendAsync<SharedSettingsResponse>(client, HttpMethod.Patch, "api/settings", new UpdateSharedSettingsRequest(CheckForUpdatesInterval: 33));
        string archive = Path.Combine(daemon.Root, "export.zip");
        await SendAsync<ConfigOperationResponse>(client, HttpMethod.Post, "api/config/export", new ExportConfigRequest(archive));
        byte[] download = await client.GetByteArrayAsync("api/config/download");
        await SendAsync<string>(client, HttpMethod.Post, "api/settings/clear-data");
        await SendAsync<SharedSettingsResponse>(client, HttpMethod.Patch, "api/settings", new UpdateSharedSettingsRequest(CheckForUpdatesInterval: 44));

        await SendAsync<ConfigOperationResponse>(client, HttpMethod.Post, "api/config/import", new ImportConfigRequest(archive));
        Assert.Equal(33, (await SendAsync<SharedSettingsResponse>(client, HttpMethod.Get, "api/settings")).CheckForUpdatesInterval);
        Assert.Equal(1, (await SendAsync<ReposListResponse>(client, HttpMethod.Get, "api/repositories")).TotalCount);

        await SendAsync<string>(client, HttpMethod.Post, "api/settings/clear-data");
        using (HttpResponseMessage uploaded = await client.PostAsync("api/config/upload?name=config.zip", new ByteArrayContent(download)))
            Assert.True(uploaded.IsSuccessStatusCode, await uploaded.Content.ReadAsStringAsync());
        Assert.Equal(1, (await SendAsync<ReposListResponse>(client, HttpMethod.Get, "api/repositories")).TotalCount);
        Assert.Empty(Directory.GetFiles(Path.Combine(daemon.Data, "transfer")));

        using HttpResponseMessage bad = await client.PostAsync("api/config/upload?name=config.zip", new ByteArrayContent([1, 2, 3]));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(1, (await SendAsync<ReposListResponse>(client, HttpMethod.Get, "api/repositories")).TotalCount);
    }

    [Theory]
    [InlineData("https://evil.example/repos/owner/bad/releases/latest", null)]
    [InlineData("https://api.github.com/repos/owner/bad/releases/latest", "https://evil.example/app.deb")]
    public async Task ImportsWithAddressesOutsideGitHubAreRefusedAndChangeNothing(string url, string? download)
    {
        await using DaemonProcess daemon = await new DaemonProcess(Repository("owner/one")).StartAsync();
        using HttpClient client = daemon.Client();
        Repo bad = new() { Url = url, Name = "owner/bad" };
        if (download is not null) bad.ReplaceAssets(["app.deb"], [download]);
        string repositories = System.Text.Json.JsonSerializer.Serialize(new[] { Repository("owner/two"), bad });
        string json = Path.Combine(daemon.Root, "repos.json");
        string archive = Path.Combine(daemon.Root, "config.zip");
        await File.WriteAllTextAsync(json, repositories);
        using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach ((string name, string content) in new[] { ("repos.json", repositories), ("settings.json", "{}") })
            {
                using StreamWriter writer = new(zip.CreateEntry(name).Open());
                await writer.WriteAsync(content);
            }
        }

        foreach (string file in new[] { json, archive })
        {
            using HttpResponseMessage refused = await client.PostAsJsonAsync("api/config/import", new ImportConfigRequest(file), ContractJson.Options);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("The address of owner/bad does not belong to a supported platform", await refused.Content.ReadAsStringAsync());
        }
        Assert.Equal("owner/one", Assert.Single((await SendAsync<ReposListResponse>(client, HttpMethod.Get, "api/repositories")).Repos).Name);
        Assert.Equal("owner/one", Assert.Single(daemon.ReadRepositories()).Name);
    }

    [Fact]
    public async Task FollowingTheLogShowsNewEntriesAndStoppingEndsConnections()
    {
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        using HttpClient client = daemon.Client();
        using EventStream log = await EventStream.OpenAsync(daemon.Client(), "api/logs/follow");
        await log.NextAsync<LogEntryResponse>("log", entry => entry.Text.StartsWith("Daemon ", StringComparison.Ordinal));
        await SendAsync<SharedSettingsResponse>(client, HttpMethod.Patch, "api/settings", new UpdateSharedSettingsRequest(LogsToKeep: 5));
        await log.NextAsync<LogEntryResponse>("log", entry => entry.Text.Contains("Settings changed: log files"));

        await SendAsync<string>(client, HttpMethod.Post, "api/daemon/stop");
        await daemon.Process.WaitForExitAsync().WaitAsync(DaemonProcess.Limit);
        Assert.Equal(0, daemon.Process.ExitCode);
        Assert.False(File.Exists(daemon.Socket));
    }

    [Fact]
    public void RequestsThatNameFilesOrControlTheDaemonAreRefusedOverTheNetwork()
    {
        (Type Controller, string Method)[] localOnly =
        [
            (typeof(ConfigController), nameof(ConfigController.Export)), (typeof(ConfigController), nameof(ConfigController.Import)),
            (typeof(DaemonController), nameof(DaemonController.Stop)), (typeof(DaemonController), nameof(DaemonController.Restart)),
            (typeof(LocalAppsController), nameof(LocalAppsController.Update))
        ];
        Assert.All(localOnly, item => Assert.NotEmpty(item.Controller.GetMethod(item.Method)!.GetCustomAttributes(typeof(LocalOnlyAttribute), false)));

        // A logged-in network request, even one that claims to be the desktop app.
        DefaultHttpContext network = new();
        network.Request.Headers["X-Ghd-Client"] = "desktop";
        AuthorizationFilterContext context = new(new ActionContext(network, new RouteData(), new ActionDescriptor()), []);
        new LocalOnlyAttribute().OnAuthorization(context);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeResult>(context.Result).StatusCode);
        Assert.Equal("web", network.Origin());
    }

    [Fact]
    public void OnlyTheOwnerCanLogInToAUsersOwnDaemon()
    {
        int asked = 0;
        CountingAuthenticator authenticator = new(() => asked++);
        LoginService login = new(authenticator, ["sudo"], _ => ["sudo"], onlyUser: "alice");
        Assert.Equal(LoginResult.InvalidCredentials, login.Login("bob", "right", "1.2.3.4"));
        Assert.Equal(0, asked);
        Assert.Equal(LoginResult.Success, login.Login("alice", "right", "1.2.3.4"));
    }

    private sealed class CountingAuthenticator(Action asked) : IPasswordAuthenticator
    {
        public bool Authenticate(string userName, string password)
        {
            asked();
            return true;
        }
    }

    private static async Task WaitForPortAsync(int port, bool open)
    {
        Stopwatch time = Stopwatch.StartNew();
        while (time.Elapsed < DaemonProcess.Limit)
        {
            using TcpClient client = new();
            bool connected;
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                connected = true;
            }
            catch (SocketException) { connected = false; }
            if (connected == open) return;
            await Task.Delay(50);
        }
        Assert.Fail($"Port {port} is not {(open ? "open" : "closed")}.");
    }
}

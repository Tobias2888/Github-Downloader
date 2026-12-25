using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using GithubDownloader.Core.GitHub;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class GitHubRequestTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "ghd-download-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => File.Delete(_file);

    [Theory]
    [InlineData("https://api.github.com/repos/owner/repo", true)]
    [InlineData("https://API.github.com:443/repos/owner/repo", true)]
    [InlineData("http://api.github.com/repos/owner/repo", false)]
    [InlineData("https://api.github.com:8443/repos/owner/repo", false)]
    [InlineData("https://evil.example/repos/owner/repo", false)]
    [InlineData("https://api.github.com.evil.example/repos/owner/repo", false)]
    [InlineData("https://api.github.com@evil.example/repos/owner/repo", false)]
    [InlineData("https://evil.example/api.github.com", false)]
    [InlineData("https://github.com/owner/repo", false)]
    public async Task OnlyGitHubsApiReceivesTheToken(string url, bool expected)
    {
        RecordingHandler handler = new();
        using HttpClient client = new(handler);
        using (HttpResponseMessage? _ = await Api.GetRequest(client, url, "secret")) { }
        await Api.DownloadFileAsync(client, url, _file, "secret", null, null, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(2, handler.Authorizations.Count);
        Assert.All(handler.Authorizations, value => Assert.Equal(expected ? "Bearer secret" : null, value?.ToString()));
    }

    [Theory]
    [InlineData("https://api.github.com/repos/owner/repo/releases/latest", true)]
    [InlineData("https://api.github.com/repos/owner/repo", true)]
    [InlineData("https://api.github.com/user", false)]
    [InlineData("https://api.github.com/repos/owner/repo/releases/latest?x=1", false)]
    [InlineData("https://evil.example/repos/owner/repo/releases/latest", false)]
    [InlineData("http://api.github.com/repos/owner/repo/releases/latest", false)]
    [InlineData("", false)]
    public void RepositoryAddressesMustBeOnGitHub(string url, bool expected) => Assert.Equal(expected, GitHubAddress.IsRepository(url));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADownloadFailsWhenTheServerStopsSending(bool sendsSomething)
    {
        using StalledServer server = new(async (stream, stop) =>
        {
            if (sendsSomething) await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npart"), stop);
            await Task.Delay(Timeout.Infinite, stop);
        });
        using HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        Stopwatch time = Stopwatch.StartNew();
        TimeoutException exception = await Assert.ThrowsAsync<TimeoutException>(() => Api.DownloadFileAsync(client, server.Url, _file, "", null, null,
            TimeSpan.FromSeconds(1), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Contains("sent no data for 1 seconds", exception.Message);
        Assert.InRange(time.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(19));
    }

    [Fact]
    public async Task ASlowDownloadMayTakeLongerThanTheInactivityTimeout()
    {
        using StalledServer server = new(async (stream, stop) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 8\r\n\r\n"), stop);
            for (int index = 0; index < 8; index++)
            {
                await Task.Delay(400, stop);
                await stream.WriteAsync("x"u8.ToArray(), stop);
            }
        });
        using HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        await Api.DownloadFileAsync(client, server.Url, _file, "", null, null, TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.Equal("xxxxxxxx", await File.ReadAllTextAsync(_file));
    }

    [Fact]
    public async Task CancellingAStalledDownloadIsNotATimeout()
    {
        using StalledServer server = new((_, stop) => Task.Delay(Timeout.Infinite, stop));
        using HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Api.DownloadFileAsync(client, server.Url, _file, "", null, null,
            TimeSpan.FromSeconds(30), cancellation.Token));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<AuthenticationHeaderValue?> Authorizations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorizations.Add(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    /// <summary>Answers one connection the way the test wants.</summary>
    private sealed class StalledServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public StalledServer(Func<NetworkStream, CancellationToken, Task> answer)
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/file";
            _ = RunAsync(answer);
        }

        public string Url { get; }

        private async Task RunAsync(Func<NetworkStream, CancellationToken, Task> answer)
        {
            try
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                NetworkStream stream = client.GetStream();
                _ = await stream.ReadAsync(new byte[4096], _stop.Token);
                await answer(stream, _stop.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException) { }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
            _stop.Dispose();
        }
    }
}

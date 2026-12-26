using System.Net;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
using Xunit;

namespace GithubDownloader.Tests;

[CollectionDefinition(nameof(ProviderTokenTests), DisableParallelization = true)]
public sealed class ProviderTokenCollection;

/// <summary>Real requests to servers on this computer. Changes the token store of the whole program.</summary>
[Collection(nameof(ProviderTokenTests))]
public sealed class ProviderTokenTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghd-tokens-" + Guid.NewGuid().ToString("N"));
    private readonly IAccessTokenStore _previous = AccessToken.Store;
    private readonly FakeForge _foreign = new();

    public ProviderTokenTests()
    {
        Directory.CreateDirectory(_root);
        AccessToken.Store = new FileAccessTokenStore(Path.Combine(_root, "github-token"));
    }

    public void Dispose()
    {
        foreach (ProviderInstance server in AccessToken.Servers) AccessToken.Remove(server);
        AccessToken.Store = _previous;
        _foreign.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static string GiteaReleases(string url) =>
        $$"""[{"tag_name":"v1","published_at":"2026-12-01T00:00:00Z","body":"","assets":[{"name":"app.bin","browser_download_url":"{{url}}"}]}]""";

    private static string GitLabReleases(string url) =>
        $$$"""[{"tag_name":"v1","released_at":"2026-12-01T00:00:00Z","assets":{"links":[{"name":"app.bin","url":"{{{url}}}","link_type":"package"}]}}]""";

    [Theory]
    [InlineData(ProviderKind.GitLab)]
    [InlineData(ProviderKind.Gitea)]
    [InlineData(ProviderKind.Forgejo)]
    public async Task PrivateProjectsWorkWithTheirTokenWhichIsDroppedOnRedirects(ProviderKind kind)
    {
        using FakeForge server = new() { RequiredToken = "secret" };
        string path = kind == ProviderKind.GitLab ? "group/sub/app" : "owner/app";
        string asset = server.Url + "/files/app.bin";
        if (kind == ProviderKind.GitLab) server.AddGitLab(path, GitLabReleases(asset));
        else server.AddGitea(path, GiteaReleases(asset), forgejo: kind == ProviderKind.Forgejo);
        server.Answers["/files/app.bin"] = new FakeForge.Answer(Redirect: _foreign.Url + "/storage/app.bin");
        _foreign.Answers["/storage/app.bin"] = new FakeForge.Answer("content", Type: "application/octet-stream");

        KeyNotFoundException missing = await Assert.ThrowsAsync<KeyNotFoundException>(() => UpdateManager.AddRepo($"{server.Url}/{path}"));
        Assert.Contains("save an access token for this server", missing.Message);

        ProviderInstance found = await UpdateManager.FindServerAsync(server.Url);
        Assert.Equal(new ProviderInstance(kind, server.Url), found);
        AccessToken.Save(found, "secret");
        AccessToken.Save(ProviderInstance.GitHub, "github-secret");
        Repo repo = await UpdateManager.AddRepo($"{server.Url}/{path}");
        Assert.Equal(kind, repo.Provider);
        Assert.True(await UpdateManager.SearchForUpdates(repo, _ => { }));
        Assert.Equal("v1", repo.Tag);
        Assert.Equal(server.Requests.Count, server.Compressed);

        string file = Path.Combine(_root, "app.bin");
        await Api.DownloadFileAsync(repo.DownloadUrls[0], file, AccessToken.For(repo.DownloadUrls[0]));
        Assert.Equal("content", await File.ReadAllTextAsync(file));
        Assert.Equal("Bearer secret", server.Requests.Last().Authorization);
        Assert.Null(Assert.Single(_foreign.Requests).Authorization);
        Assert.Equal(0, _foreign.Compressed);
        Assert.DoesNotContain(server.Requests, request => request.Authorization?.Contains("github-secret") == true);
    }

    [Fact]
    public async Task LinksToOtherServersGetNoToken()
    {
        ProviderInstance server = new(ProviderKind.GitLab, "http://127.0.0.1:1");
        AccessToken.Save(server, "secret");
        _foreign.Answers["/app.bin"] = new FakeForge.Answer("content", Type: "application/octet-stream");
        string url = _foreign.Url + "/app.bin";
        Assert.Null(AccessToken.For(url));
        // Even if it were passed by mistake.
        await Api.DownloadFileAsync(url, Path.Combine(_root, "app.bin"), new Credential(server, "secret"));
        Assert.Null(Assert.Single(_foreign.Requests).Authorization);
    }

    [Fact]
    public void EveryServerHasItsOwnTokenAndUnencryptedServersGetNone()
    {
        ProviderInstance gitlab = new(ProviderKind.GitLab, "https://gitlab.com");
        ProviderInstance nested = new(ProviderKind.Gitea, "https://gitlab.com/gitea");
        AccessToken.Save(ProviderInstance.GitHub, "one");
        AccessToken.Save(gitlab, "two");
        AccessToken.Save(nested, "three");
        Assert.Equal("one", AccessToken.For("https://api.github.com/repos/a/b")?.Token);
        Assert.Equal("two", AccessToken.For("https://gitlab.com/api/v4/projects/1")?.Token);
        Assert.Equal("three", AccessToken.For("https://gitlab.com/gitea/api/v1/repos/a/b")?.Token);
        Assert.Null(AccessToken.For("https://codeberg.org/api/v1/repos/a/b"));
        Assert.Equal(new[] { gitlab, nested }, AccessToken.Servers);
        // The file of older versions keeps its meaning.
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "github-token")));

        AccessToken.Remove(gitlab);
        Assert.Null(AccessToken.For("https://gitlab.com/api/v4/projects/1"));
        Assert.Equal(new[] { nested }, AccessToken.Servers);
        Assert.Throws<ArgumentException>(() => AccessToken.Save(new ProviderInstance(ProviderKind.Gitea, "http://git.example.org"), "four"));
        Assert.Equal(new[] { nested }, AccessToken.Servers);
        string list = File.ReadAllText(Path.Combine(FileManager.AppdataPath, "token-servers.json"));
        Assert.DoesNotContain("three", list);
    }

    [Theory]
    [InlineData(200, "text/html", "sent a web page instead of the file")]
    [InlineData(404, "application/json", "HTTP 404")]
    [InlineData(500, "application/json", "Try again later")]
    public async Task AnAnswerThatIsNoFileIsExplainedAndNotSaved(int status, string type, string expected)
    {
        _foreign.Answers["/app.deb"] = new FakeForge.Answer("<html>Sign in</html>", status, type);
        string file = Path.Combine(_root, "app.deb");
        DownloadException exception = await Assert.ThrowsAsync<DownloadException>(() => Api.DownloadFileAsync(_foreign.Url + "/app.deb", file));
        Assert.Contains(expected, exception.Message);
        Assert.False(File.Exists(file));
    }
}

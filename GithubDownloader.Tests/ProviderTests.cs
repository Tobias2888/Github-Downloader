using System.Net;
using System.Text.Json;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
using GithubDownloader.Core.Repositories;
using Xunit;

namespace GithubDownloader.Tests;

/// <summary>Reads shortened answers of gitlab.com, codeberg.org and gitea.com, saved in December 2026.</summary>
public sealed class ProviderTests
{
    private const string GitLabRelease = """
        {"tag_name":"v1.141.0","name":"v1.141.0","description":"## Changelog","created_at":"2026-12-22T12:18:36.859Z","released_at":"2026-12-22T12:18:36.859Z","upcoming_release":false,
         "assets":{"count":3,"sources":[{"format":"zip","url":"https://gitlab.com/gitlab-org/cli/-/archive/v1.141.0/cli-v1.141.0.zip"}],
          "links":[{"id":15341551,"name":"glab_1.141.0_linux_armv6.tar.gz","url":"https://gitlab.com/api/v4/projects/gitlab-org%2Fcli/packages/generic/glab/1%2E141%2E0/glab_1%2E141%2E0_linux_armv6%2Etar%2Egz","direct_asset_url":"https://gitlab.com/gitlab-org/cli/-/releases/v1.141.0/downloads/glab_1.141.0_linux_armv6.tar.gz","link_type":"other"},
                   {"id":2,"name":"Linux package","url":"https://downloads.example.org/files/app_1.0_amd64.deb","link_type":"package"},
                   {"id":3,"name":"Container image","url":"https://gitlab.com/gitlab-org/cli/container_registry/1","link_type":"image"},
                   {"id":4,"name":"Announcement","url":"https://blog.example.org/release","link_type":"other"}]}}
        """;

    private const string ForgejoRelease = """
        {"id":14756438,"tag_name":"v17.0.5","target_commitish":"","name":"v17.0.5","body":"See the notes","url":"https://codeberg.org/api/v1/repos/forgejo/forgejo/releases/14756438",
         "html_url":"https://codeberg.org/forgejo/forgejo/releases/tag/v17.0.5","hide_archive_links":false,"draft":false,"prerelease":false,"created_at":"2026-12-23T22:22:30+01:00","published_at":"2026-12-23T22:22:30+01:00",
         "assets":[{"id":2464721,"name":"forgejo-17.0.5-linux-amd64","size":122862152,"download_count":2695,"created_at":"2026-12-23T22:22:33+01:00","uuid":"7bb37099-0901-4109-90cb-804bafcb3aaa","browser_download_url":"https://codeberg.org/forgejo/forgejo/releases/download/v17.0.5/forgejo-17.0.5-linux-amd64","type":"attachment"}],
         "archive_download_count":{"zip":5,"tar_gz":243}}
        """;

    /// <summary>Answers by address; everything else does not exist.</summary>
    private sealed class Requests(Dictionary<string, (int Status, string Body)> answers)
    {
        public List<string> Sent { get; } = [];

        public Task<HttpResponseMessage?> SendAsync(string url)
        {
            Sent.Add(url);
            (int status, string body) = answers.GetValueOrDefault(url, (404, "{\"message\":\"404 Project Not Found\"}"));
            return Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) });
        }
    }

    [Theory]
    [InlineData("https://api.github.com/repos/owner/repo/releases/latest", "GitHub", "owner/repo")]
    [InlineData("https://gitlab.com/api/v4/projects/group/sub/project", "GitLab", "gitlab.com/group/sub/project")]
    [InlineData("https://codeberg.org/api/v1/repos/owner/repo", "Forgejo", "codeberg.org/owner/repo")]
    [InlineData("http://example.org:3000/git/api/v1/repos/owner/repo", "Gitea", "example.org:3000/git/owner/repo")]
    public void SavedAddressesNameOneRepository(string url, string kind, string name)
    {
        Assert.True(RepositoryAddress.TryParse(url, Enum.Parse<ProviderKind>(kind), out RepositoryAddress? address));
        Assert.Equal(kind, address.Instance.Kind.ToString());
        Assert.Equal(name, address.Name);
        Assert.Equal(url, address.Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://api.github.com/user")]
    [InlineData("https://api.github.com/repos/owner/repo/releases/latest?x=1")]
    [InlineData("http://api.github.com/repos/owner/repo/releases/latest")]
    [InlineData("https://evil.example/repos/owner/repo/releases/latest")]
    [InlineData("https://api.github.com@evil.example/api/v1/repos/owner/repo")]
    [InlineData("https://codeberg.org/api/v1/repos/owner/repo/releases")]
    [InlineData("https://gitlab.com/api/v4/projects/group/..%2f..%2fuser")]
    [InlineData("file:///api/v1/repos/owner/repo")]
    public void OtherAddressesAreNotRepositories(string url) => Assert.False(RepositoryAddress.TryParse(url, ProviderKind.Gitea, out RepositoryAddress? _));

    [Theory]
    [InlineData("https://github.com/owner/repo", "https://api.github.com/repos/owner/repo")]
    [InlineData("github.com/owner/repo/releases/tag/v1", "https://api.github.com/repos/owner/repo")]
    [InlineData("https://www.github.com/owner/repo.git", "https://api.github.com/repos/owner/repo")]
    [InlineData("https://gitlab.com/group/sub/project/-/releases/v1", "https://gitlab.com/api/v4/projects/group%2Fsub%2Fproject")]
    [InlineData("https://codeberg.org/owner/repo/releases", "https://codeberg.org/api/v1/repos/owner/repo")]
    [InlineData("https://gitea.com/owner/repo?tab=1#top", "https://gitea.com/api/v1/repos/owner/repo")]
    public async Task LinksOfPublicServersNeedNoDetection(string link, string expected)
    {
        Requests requests = new([]);
        KeyNotFoundException exception = await Assert.ThrowsAsync<KeyNotFoundException>(() => new ReleaseService(requests.SendAsync).AddRepo(link));
        Assert.Equal(expected, Assert.Single(requests.Sent));
        Assert.Contains("was not found on", exception.Message);
    }

    [Theory]
    [InlineData("owner", "app", null, null, "https://api.github.com/repos/owner/app")]
    [InlineData("group/sub", "app", "GitLab", null, "https://gitlab.com/api/v4/projects/group%2Fsub%2Fapp")]
    [InlineData(" owner ", "app", "Forgejo", " ", "https://codeberg.org/api/v1/repos/owner/app")]
    [InlineData("owner", "app", "Gitea", null, "https://gitea.com/api/v1/repos/owner/app")]
    [InlineData("owner", "app", null, "codeberg.org", "https://codeberg.org/api/v1/repos/owner/app")]
    [InlineData("owner", "app", "Gitea", "http://example.org:3000/git/", "http://example.org:3000/git/api/v1/repos/owner/app")]
    public async Task OwnerAndNameWorkOnEveryPlatform(string owner, string name, string? kind, string? server, string expected)
    {
        Requests requests = new([]);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            new ReleaseService(requests.SendAsync).AddRepo(owner, name, kind is null ? null : Enum.Parse<ProviderKind>(kind), server));
        Assert.Equal(expected, Assert.Single(requests.Sent));
    }

    [Theory]
    [InlineData("a/b", "app", null)]
    [InlineData("", "app", null)]
    [InlineData("owner", "", "GitLab")]
    [InlineData("owner", "../user", "GitLab")]
    [InlineData("owner", "app?x=1", "Forgejo")]
    public async Task OtherOwnersAndNamesAreRefusedWithoutARequest(string owner, string name, string? kind)
    {
        Requests requests = new([]);
        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            new ReleaseService(requests.SendAsync).AddRepo(owner, name, kind is null ? null : Enum.Parse<ProviderKind>(kind), null));
        Assert.Contains("is not a valid owner and repository name", exception.Message);
        Assert.Empty(requests.Sent);
    }

    [Theory]
    [InlineData("/api/forgejo/v1/version", 200, "{\"version\":\"13.0\"}", "Forgejo")]
    [InlineData("/api/v1/version", 200, "{\"version\":\"1.25\"}", "Gitea")]
    [InlineData("/api/v4/version", 401, "{\"message\":\"401 Unauthorized\"}", "GitLab")]
    [InlineData("/api/v1/version", 200, "<html>Sign in</html>", null)]
    public async Task SelfHostedServersAreRecognizedByTheirApi(string path, int status, string body, string? expected)
    {
        Requests requests = new(new() { ["https://git.example.org" + path] = (status, body) });
        Task<ProviderInstance> find = new RepositoryLocator(requests.SendAsync, []).FindInstanceAsync("git.example.org/", null);
        if (expected is null) Assert.Contains("choose the platform yourself", (await Assert.ThrowsAsync<ArgumentException>(() => find)).Message);
        else Assert.Equal(new ProviderInstance(Enum.Parse<ProviderKind>(expected), "https://git.example.org"), await find);
    }

    [Fact]
    public async Task ServersInAFolderAreFoundWithAndWithoutAChosenPlatform()
    {
        Requests requests = new(new()
        {
            // The root of the host answers as well, but has no such repository.
            ["https://example.org/api/v1/version"] = (200, "{\"version\":\"1.25\"}"),
            ["https://example.org/git/api/v1/version"] = (200, "{\"version\":\"1.25\"}"),
            ["https://example.org/git/api/v1/repos/owner/repo"] = (200, "{\"full_name\":\"Owner/Repo\",\"html_url\":\"https://example.org/git/Owner/Repo\"}")
        });
        foreach (ProviderKind? kind in new ProviderKind?[] { null, ProviderKind.Gitea })
        {
            Repo repo = await new ReleaseService(requests.SendAsync).AddRepo("https://example.org/git/owner/repo", kind);
            // The server's spelling, so that the same repository cannot be added twice.
            Assert.Equal("https://example.org/git/api/v1/repos/Owner/Repo", repo.Url);
            Assert.Equal("example.org/git/Owner/Repo", repo.Name);
            Assert.Equal(ProviderKind.Gitea, repo.Provider);
        }
    }

    [Fact]
    public async Task GitLabReleasesOfferTheirFilesAndExplainWhatIsMissing()
    {
        Requests requests = new(new()
        {
            ["https://gitlab.com/api/v4/projects/gitlab-org%2Fsub%2Fcli/releases?per_page=100"] = (200, $"[{GitLabRelease}]"),
            ["https://gitlab.com/api/v4/projects/gitlab-org%2Fsub%2Fcli/releases/feature%2Fv1"] = (200, GitLabRelease)
        });
        Repo repo = new() { Url = "https://gitlab.com/api/v4/projects/gitlab-org/sub/cli", Name = "gitlab.com/gitlab-org/sub/cli" };
        foreach (string target in new[] { "latest", "feature/v1" })
        {
            repo.TargetTag = target;
            Assert.True(await new ReleaseService(requests.SendAsync).SearchForUpdates(repo, _ => { }));
            Assert.Equal("v1.141.0", repo.Tag);
            Assert.Equal("## Changelog", repo.LatestChangelog);
            // A title that is no file name is replaced by the name in the address.
            Assert.Equal(new[] { "glab_1.141.0_linux_armv6.tar.gz", "app_1.0_amd64.deb" }, repo.AssetNames);
            Assert.Equal("https://downloads.example.org/files/app_1.0_amd64.deb", repo.DownloadUrls[1]);
            Assert.Contains("Not shown: 2 links", repo.AssetSelectionStatus);
        }
    }

    [Fact]
    public async Task ForgejoReleasesUseTheirWebAddressForDownloads()
    {
        Requests requests = new(new() { ["https://codeberg.org/api/v1/repos/forgejo/forgejo/releases?limit=100"] = (200, $"[{ForgejoRelease}]") });
        Repo repo = new() { Url = "https://codeberg.org/api/v1/repos/forgejo/forgejo", Name = "codeberg.org/forgejo/forgejo", Provider = ProviderKind.Forgejo };
        Assert.True(await new ReleaseService(requests.SendAsync).SearchForUpdates(repo, _ => { }));
        Assert.Equal("v17.0.5", repo.Tag);
        Assert.Equal("https://codeberg.org/forgejo/forgejo/releases/download/v17.0.5/forgejo-17.0.5-linux-amd64", Assert.Single(repo.DownloadUrls));
        Assert.Empty(repo.AssetNote);
    }

    [Fact]
    public async Task ARenamedProjectIsAskedForAtItsCurrentPath()
    {
        // A redirect from the old path would lose the access token.
        Requests requests = new([]);
        Repo repo = new() { Url = "https://gitlab.com/api/v4/projects/old/app", Name = "gitlab.com/new/app" };
        Assert.False(await new ReleaseService(requests.SendAsync).SearchForUpdates(repo, _ => { }));
        Assert.Equal("https://gitlab.com/api/v4/projects/new%2Fapp/releases?per_page=100", Assert.Single(requests.Sent));
    }

    [Theory]
    [InlineData(null, "No response from GitLab (gitlab.com)")]
    [InlineData(401, "GitLab (gitlab.com) authentication failed")]
    [InlineData(404, "access for private")]
    [InlineData(200, "not understood")]
    public async Task FailuresNameTheServerAndKeepTheOldRelease(int? status, string expected)
    {
        Repo repo = new() { Url = "https://gitlab.com/api/v4/projects/group/app", Name = "gitlab.com/group/app", Tag = "v1" };
        string last = "";
        Assert.False(await new ReleaseService(_ => Task.FromResult(status is int code
            ? new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("<html>") } : null)).SearchForUpdates(repo, message => last = message));
        Assert.Contains(expected, last);
        Assert.Equal("v1", repo.Tag);
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\evil.exe", "evil.exe")]
    [InlineData("..", "")]
    [InlineData("a:b.zip", "a_b.zip")]
    public void AssetNamesCannotLeaveTheDownloadFolder(string name, string expected) => Assert.Equal(expected, ReleaseProvider.SafeFileName(name));

    [Theory]
    [InlineData("https://git.example.org", "https://git.example.org/api/v4/projects/1", true)]
    [InlineData("https://git.example.org", "https://GIT.example.org:443/x", true)]
    [InlineData("https://git.example.org", "https://git.example.org:8443/x", false)]
    [InlineData("https://git.example.org", "http://git.example.org/x", false)]
    [InlineData("https://git.example.org", "https://git.example.org.evil.example/x", false)]
    [InlineData("https://git.example.org", "https://git.example.org@evil.example/x", false)]
    [InlineData("https://example.org/git", "https://example.org/git/api/v1/x", true)]
    [InlineData("https://example.org/git", "https://example.org/github/x", false)]
    [InlineData("https://example.org/git", "https://example.org/git/../other", false)]
    [InlineData("http://git.example.org", "http://git.example.org/x", false)]
    [InlineData("http://127.0.0.1:3000", "http://127.0.0.1:3000/x", true)]
    public void ATokenOnlyGoesToItsOwnServer(string server, string address, bool expected) =>
        Assert.Equal(expected, new ProviderInstance(ProviderKind.Gitea, server).MayReceiveToken(new Uri(address)));

    [Fact]
    public void RepositoriesWithTheSamePathOnOtherServersUseOtherFilesAndGitHubKeepsItsNames()
    {
        string[] names = ["owner/app", "gitlab.com/owner/app", "codeberg.org/owner/app", "gitlab.com/owner/sub/app", "gitlab.com/owner/sub-app", "gitlab.com/owner-sub/app"];
        Repo[] repos = names.Select(name => new Repo { Url = "", Name = name, DownloadPath = "/downloads" }).ToArray();
        Assert.Equal(names.Length, repos.Select(InstallationManager.GetAppImageId).Distinct().Count());
        Assert.Equal(names.Length, repos.Select(repo => repo.ExtractionDirectory).Distinct().Count());
        Assert.Equal(names.Length, names.Select(RepositoryNames.ArchiveEntryFileName).Distinct().Count());
        string[] folders = repos.Select(RepositoryArchiveInstaller.GetInstallationDirectory).ToArray();
        Assert.All(folders, folder => Assert.DoesNotContain(folders, other => other.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
        Assert.Equal(names.Length, folders.Distinct().Count());

        Assert.Equal("owner-app", InstallationManager.GetAppImageId(repos[0]));
        Assert.Equal(Path.Combine("/downloads", "owner-app"), repos[0].ExtractionDirectory);
        Assert.Equal("owner_app.desktop", RepositoryNames.ArchiveEntryFileName(names[0]));
        Assert.EndsWith(Path.Combine("owner", "app"), folders[0]);
    }

    [Theory]
    [InlineData("a/../../b")]
    [InlineData("host/../../..")]
    public void InstallationFoldersOfImportedNamesStayInside(string name)
    {
        string folder = RepositoryArchiveInstaller.GetInstallationDirectory(new Repo { Url = "", Name = name });
        Assert.Equal(folder, Path.GetFullPath(folder));
        Assert.Equal("other_servers", Path.GetFileName(Path.GetDirectoryName(folder)));
    }

    [Fact]
    public void ConfigurationsOfOlderVersionsBelongToGitHub()
    {
        Repo repo = Assert.Single(ConfigurationArchive.ParseRepositories("""[{"Url":"https://api.github.com/repos/owner/app/releases/latest","Name":"owner/app","Tag":"v1"}]"""));
        Assert.Equal(ProviderKind.GitHub, repo.Provider);
        Assert.Empty(repo.SkippedTags);
        Assert.Equal("https://api.github.com/repos/owner/app", ReleaseProvider.For(ProviderInstance.GitHub).RepositoryUrl(RepositoryAddress.Of(repo)!));
    }

    [Theory]
    [InlineData("https://gitlab.com/api/v4/projects/group/app", "https://downloads.example.org/app.deb", true)]
    [InlineData("https://gitlab.com/api/v4/projects/group/app", "file:///etc/passwd", false)]
    [InlineData("https://api.github.com/repos/owner/app/releases/latest", "https://github.com/owner/app/releases/download/v1/app.deb", true)]
    [InlineData("https://api.github.com/repos/owner/app/releases/latest", "https://downloads.example.org/app.deb", false)]
    public void ImportsAcceptSupportedAddressesOnly(string url, string download, bool accepted)
    {
        Repo repo = new() { Url = url, Name = "app" };
        repo.ReplaceAssets(["app.deb"], [download]);
        string json = JsonSerializer.Serialize(new[] { repo });
        if (accepted) Assert.Single(ConfigurationArchive.ParseRepositories(json));
        else Assert.Throws<InvalidDataException>(() => ConfigurationArchive.ParseRepositories(json));
    }
}

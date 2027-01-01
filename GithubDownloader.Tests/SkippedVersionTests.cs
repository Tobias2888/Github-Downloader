using System.Net;
using System.Text.Json;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Operations;
using GithubDownloader.Core.Repositories;
using GithubDownloader.Core.Contracts;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class SkippedVersionTests
{
    private static Repo NewRepo(params string[] skipped) => new()
    {
        Url = "https://api.github.com/repos/owner/app/releases/latest", Name = "owner/app", CurrentInstallTag = "v1", SkippedTags = [.. skipped]
    };

    /// <summary>Checks with releases v1, v2 … up to the given one, newest first; "-pre" marks pre-releases.</summary>
    private static async Task CheckAsync(Repo repo, params string[] tags)
    {
        Response[] releases = tags.Select((tag, index) => new Response
        {
            tag_name = tag, published_at = $"2026-12-{index + 1:00}", prerelease = tag.EndsWith("-pre"),
            assets = [new Assets { name = "app.exe", url = "https://api.github.com/assets/1" }]
        }).ToArray();
        Assert.True(await UpdateManager.SearchForUpdates(repo, _ => { }, url => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(url.EndsWith("/releases/latest") ? HttpStatusCode.NotFound : HttpStatusCode.OK)
        {
            Content = new StringContent(url.Contains("/tags/") ? JsonSerializer.Serialize(releases.Single(release => url.EndsWith("/" + release.tag_name))) : JsonSerializer.Serialize(releases))
        })));
    }

    [Fact]
    public async Task TheNextSuitableReleaseIsOfferedAndLaterOnesAgain()
    {
        Repo repo = NewRepo("v3", "v4");
        await CheckAsync(repo, "v1", "v2", "v3", "v4", "v5-pre");
        Assert.Equal("v2", repo.Tag);
        Assert.True(repo.HasUpdate);
        Assert.Contains("v4", repo.Tags);

        await CheckAsync(repo, "v1", "v2", "v3", "v4", "v5");
        Assert.Equal("v5", repo.Tag);

        // Each one can be allowed again by itself.
        repo.SkippedTags = ["v4"];
        await CheckAsync(repo, "v1", "v2", "v3", "v4");
        Assert.Equal("v3", repo.Tag);
    }

    [Fact]
    public async Task SkippingTheOnlyUpdateLeavesTheInstalledVersion()
    {
        Repo repo = NewRepo("v2");
        await CheckAsync(repo, "v1", "v2");
        Assert.Equal("v1", repo.Tag);
        Assert.True(repo.IsUpToDate);
        Assert.False(repo.HasUpdate);
    }

    [Fact]
    public async Task SkippingTheInstalledVersionDoesNotOfferAnOlderOne()
    {
        Repo repo = NewRepo("v2");
        repo.CurrentInstallTag = "v2";
        repo.AutoExtract = false;
        await CheckAsync(repo, "v1", "v2");
        // .exe files are installers everywhere, so the installed version counts.
        await CheckAsync(repo, "v1", "v2");
        Assert.Equal("v2", repo.Tag);
        Assert.False(repo.HasUpdate);
        await CheckAsync(repo, "v1", "v2", "v3");
        Assert.True(repo.HasUpdate);
    }

    [Fact]
    public async Task IfEverythingIsSkippedNothingIsOffered()
    {
        Repo repo = NewRepo("v1", "v2");
        repo.CurrentInstallTag = "";
        await CheckAsync(repo, "v1", "v2");
        Assert.False(repo.HasRelease);
        Assert.False(repo.HasUpdate);
        Assert.Contains("apart from skipped versions", repo.ReleaseStatus);
    }

    [Fact]
    public async Task APinToASkippedVersionIsNoUpdateAndNeedsConsent()
    {
        Repo repo = NewRepo("v2");
        repo.TargetTag = "v2";
        await CheckAsync(repo, "v1", "v2", "v3");
        Assert.Equal("v2", repo.Tag);
        Assert.True(repo.IsOfferedVersionSkipped);
        Assert.False(repo.HasUpdate);
        repo.DownloadAssetIndex = 0;
        Assert.Equal("skippedVersion", UpdatePreviews.Describe(repo, reinstall: false, respectExclusion: false, allowSkipped: false).Status);
        Assert.Equal("update", UpdatePreviews.Describe(repo, reinstall: false, respectExclusion: false, allowSkipped: true).Status);
    }

    [Fact]
    public void TheListSurvivesSavingImportingAndTheApi()
    {
        Repo repo = NewRepo("v2", "v4");
        Assert.Equal(repo.SkippedTags, Assert.Single(ConfigurationArchive.ParseRepositories(JsonSerializer.Serialize(new[] { repo }))).SkippedTags);
        string json = JsonSerializer.Serialize(RepoContracts.ToResponse(repo), ContractJson.Options);
        Assert.Equal(repo.SkippedTags, RepoContracts.ToRepo(JsonSerializer.Deserialize<GithubDownloader.Core.Contracts.RepoResponse>(json, ContractJson.Options)!).SkippedTags);
    }

    [Fact]
    public void IdsAreAddedOnceStayAndAreNeverShared()
    {
        Repo[] repos = [NewRepo(), NewRepo(), NewRepo()];
        repos[1].Id = repos[2].Id = "r12345678";
        Assert.True(RepositoryIds.Ensure(repos));
        Assert.Equal(3, repos.Select(repo => repo.Id).Distinct().Count());
        Assert.All(repos, repo => Assert.True(RepositoryIds.IsValid(repo.Id)));
        Assert.Equal("r12345678", repos[1].Id);
        Assert.False(RepositoryIds.Ensure(repos));

        // An import from an older version does not change the ID that scripts use.
        Repo imported = NewRepo();
        Assert.True(RepositoryIds.Ensure([imported], [repos[1]]));
        Assert.Equal("r12345678", imported.Id);
    }
}

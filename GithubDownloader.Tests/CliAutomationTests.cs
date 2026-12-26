using System.Text.Json;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
using Xunit;

namespace GithubDownloader.Tests;

/// <summary>The command line with a real daemon and a server on this computer that answers like Gitea.</summary>
public sealed class CliAutomationTests
{
    private static Repo Repository(FakeForge server, string path, string? installed = null) => new()
    {
        Url = $"{server.Url}/api/v1/repos/{path}", Name = $"{new Uri(server.Url).Authority}/{path}", Provider = ProviderKind.Gitea,
        AssetRule = "*.bin", CurrentInstallTag = installed ?? "", LastDownloadTag = installed ?? ""
    };

    private static string Releases(FakeForge server, params string[] tags) => "[" + string.Join(',', tags.Select((tag, index) =>
        $$"""{"tag_name":"{{tag}}","published_at":"2026-12-{{index + 1:00}}T00:00:00Z","body":"","assets":[{"name":"app.bin","browser_download_url":"{{server.Url}}/files/{{tag}}/app.bin"}]}""")) + "]";

    private static async Task<(int Code, JsonElement Json, string Error)> RunAsync(DaemonProcess daemon, params string[] args)
    {
        (int code, string output, string error) = await daemon.RunCliAsync(args);
        JsonElement json = JsonDocument.Parse(output).RootElement;
        Assert.Equal(code, json.GetProperty("exitCode").GetInt32());
        Assert.Equal(code == 0, json.GetProperty("error").ValueKind == JsonValueKind.Null);
        return (code, json, error);
    }

    private static JsonElement Item(JsonElement result, string property = "repositories", int index = 0) =>
        property == "repositories" ? result.GetProperty(property)[index] : result.GetProperty(property);

    [Fact]
    public async Task IdsAreSavedAtTheFirstStartAndSurviveSorting()
    {
        if (!OperatingSystem.IsLinux()) return;
        using FakeForge server = new();
        await using DaemonProcess daemon = await new DaemonProcess(Repository(server, "owner/one"), Repository(server, "owner/two"), Repository(server, "owner/two")) { Offline = true }.StartAsync();
        string[] ids = daemon.ReadRepositories().Select(repo => repo.Id).ToArray();
        // Two entries for the same repository are two entries.
        Assert.Equal(3, ids.Distinct().Count());
        JsonElement list = (await RunAsync(daemon, "list", "repos", "--json")).Json;
        Assert.Equal(ids, list.GetProperty("repositories").EnumerateArray().Select(repo => repo.GetProperty("id").GetString()!));

        Assert.Equal(0, (await daemon.RunCliAsync("repo", ids[2], "set-channel", "prerelease")).ExitCode);
        using (HttpClient client = daemon.Client())
        using (HttpResponseMessage moved = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(client, "api/repositories/order", new { repoUrls = new[] { ids[2], ids[1], ids[0] } }))
            Assert.True(moved.IsSuccessStatusCode);
        JsonElement repo = Item((await RunAsync(daemon, "repo", ids[2], "--json")).Json, "repository");
        Assert.Equal(0, repo.GetProperty("position").GetInt32());
        Assert.Equal("prerelease", repo.GetProperty("channel").GetString());
        Assert.Equal("stable", Item((await RunAsync(daemon, "repo", ids[1], "--json")).Json, "repository").GetProperty("channel").GetString());

        Assert.Equal(0, (await RunAsync(daemon, "remove", ids[2], "--json")).Code);
        (int code, JsonElement json, string error) = await RunAsync(daemon, "repo", ids[2], "--json");
        Assert.Equal(3, code);
        Assert.Contains(ids[2], json.GetProperty("error").GetString());
        Assert.Contains("list repos", error);
        Assert.Equal(new[] { ids[1], ids[0] }, daemon.ReadRepositories().Select(saved => saved.Id));
    }

    [Fact]
    public async Task ChecksAndUpdatesReportEveryRepository()
    {
        if (!OperatingSystem.IsLinux()) return;
        using FakeForge server = new();
        server.AddGitea("owner/good", Releases(server, "v1", "v2"));
        server.AddGitea("owner/current", Releases(server, "v1"));
        server.Answers["/files/v2/app.bin"] = new FakeForge.Answer("new", Type: "application/octet-stream");
        Repo[] repos = [Repository(server, "owner/good", "v1"), Repository(server, "owner/missing", "v1"), Repository(server, "owner/current", "v1")];
        await using DaemonProcess daemon = new(repos);
        string downloads = Path.Combine(daemon.Root, "downloads");
        Directory.CreateDirectory(downloads);
        foreach (Repo repo in repos) repo.DownloadPath = downloads;
        await File.WriteAllTextAsync(Path.Combine(daemon.Data, "repos.json"), JsonSerializer.Serialize(repos));
        await daemon.StartAsync();

        (int checkCode, JsonElement check, string progress) = await RunAsync(daemon, "check", "--json");
        Assert.Equal(4, checkCode);
        Assert.Contains("Checking for", progress);
        Assert.Equal(new[] { "succeeded", "failed", "succeeded" }, check.GetProperty("repositories").EnumerateArray().Select(item => item.GetProperty("status").GetString()));
        Assert.True(Item(check).GetProperty("updateAvailable").GetBoolean());
        Assert.Contains("404", Item(check, index: 1).GetProperty("checkError").GetString());

        string before = await File.ReadAllTextAsync(Path.Combine(daemon.Data, "repos.json"));
        (int dryCode, JsonElement dry, string _) = await RunAsync(daemon, "update", "--all", "--dry-run", "--json");
        Assert.Equal(4, dryCode);
        Assert.True(dry.GetProperty("dryRun").GetBoolean());
        JsonElement planned = Item(dry);
        Assert.Equal(daemon.ReadRepositories()[0].Id, planned.GetProperty("id").GetString());
        Assert.Equal(0, (await RunAsync(daemon, "reinstall", daemon.ReadRepositories()[0].Id, "--dry-run", "--json")).Code);
        Assert.Equal(("update", "v1", "v2", "app.bin", "save"), (planned.GetProperty("status").GetString()!, planned.GetProperty("installedVersion").GetString()!,
            planned.GetProperty("offeredVersion").GetString()!, planned.GetProperty("fileName").GetString()!, planned.GetProperty("action").GetString()!));
        Assert.Equal("upToDate", Item(dry, index: 2).GetProperty("status").GetString());
        Assert.Equal(before, await File.ReadAllTextAsync(Path.Combine(daemon.Data, "repos.json")));
        Assert.Empty(Directory.GetFileSystemEntries(downloads));
        Assert.DoesNotContain(server.Requests, request => request.Path.StartsWith("/files/"));

        (int code, JsonElement update, string _) = await RunAsync(daemon, "update", "--all", "--json");
        Assert.Equal(4, code);
        Assert.Equal(("succeeded", "v2"), (Item(update).GetProperty("status").GetString()!, Item(update).GetProperty("installedVersion").GetString()!));
        Assert.Contains("404", Item(update, index: 1).GetProperty("checkError").GetString());
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(downloads, "app.bin")));

        // A failed download is a failed action, which weighs more than a failed check.
        server.AddGitea("owner/good", Releases(server, "v1", "v2", "v3"));
        (code, update, _) = await RunAsync(daemon, "update", "--all", "--json");
        Assert.Equal(1, code);
        Assert.Contains("HTTP 404", Item(update).GetProperty("message").GetString());
    }

    [Fact]
    public async Task SkippedVersionsAreOnlyInstalledOnRequest()
    {
        if (!OperatingSystem.IsLinux()) return;
        using FakeForge server = new();
        server.AddGitea("owner/app", Releases(server, "v1", "v2", "v3"));
        server.Answers["/files/v3/app.bin"] = new FakeForge.Answer("three", Type: "application/octet-stream");
        server.Answers["/api/v1/repos/owner/app/releases/tags/v3"] = new FakeForge.Answer(Releases(server, "v3").Trim('[', ']'));
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        (int added, JsonElement add, string addError) = await RunAsync(daemon, "add", $"{server.Url}/owner/app", "--json");
        Assert.True(added == 0, addError);
        string id = Item(add, "repository").GetProperty("id").GetString()!;
        Assert.Equal("gitea", Item(add, "repository").GetProperty("provider").GetString());
        Assert.Equal(1, (await RunAsync(daemon, "add", $"{server.Url}/owner/app", "--json")).Code);
        // The same one by its names is found on the same server.
        (int again, JsonElement tracked, string _) = await RunAsync(daemon, "add", "owner", "app", "--server", server.Url, "--json");
        Assert.Equal(1, again);
        Assert.Contains("owner/app is already tracked", tracked.GetProperty("error").GetString());
        Assert.Equal(3, (await RunAsync(daemon, "add", $"{server.Url}/owner/other", "--json")).Code);
        string downloads = Path.Combine(daemon.Root, "downloads");
        Directory.CreateDirectory(downloads);
        Assert.Equal(0, (await daemon.RunCliAsync("repo", id, "set-downloadpath", downloads)).ExitCode);
        Assert.Equal(0, (await daemon.RunCliAsync("repo", id, "set-asset-rule", "*.bin")).ExitCode);

        Assert.Equal(0, (await daemon.RunCliAsync("repo", id, "skip")).ExitCode);
        Assert.Equal(2, (await daemon.RunCliAsync("repo", id, "skip", "v9")).ExitCode);
        (int checkCode, JsonElement check, string _) = await RunAsync(daemon, "check", id, "--json");
        Assert.Equal((0, "v2"), (checkCode, Item(check).GetProperty("offeredVersion").GetString()));
        Assert.Equal("v3", Assert.Single(daemon.ReadRepositories()[0].SkippedTags));

        Assert.Equal(0, (await daemon.RunCliAsync("repo", id, "set-version", "v3")).ExitCode);
        (int refused, JsonElement result, string _) = await RunAsync(daemon, "update", id, "--json");
        Assert.Equal(1, refused);
        Assert.Contains("--allow-skipped", result.GetProperty("error").GetString());
        // The batch leaves it out without failing.
        (int batch, JsonElement all, string _) = await RunAsync(daemon, "update", "--all", "--json");
        Assert.Equal((0, "skipped"), (batch, Item(all).GetProperty("status").GetString()));
        Assert.Contains("marked as skipped", Item(all).GetProperty("message").GetString());
        Assert.Empty(Directory.GetFiles(downloads));

        (int code, string output, string error) = await daemon.RunCliAsync("update", id, "--allow-skipped");
        Assert.True(code == 0, error);
        Assert.Contains("although it is marked as skipped", output);
        Assert.Equal("three", await File.ReadAllTextAsync(Path.Combine(downloads, "app.bin")));

        Assert.Equal(0, (await daemon.RunCliAsync("repo", id, "unskip", "v3")).ExitCode);
        Assert.Equal(2, (await daemon.RunCliAsync("repo", id, "unskip", "v3")).ExitCode);
        Assert.Empty(daemon.ReadRepositories()[0].SkippedTags);
    }

    [Theory]
    [InlineData("check", "--dry-run")]
    [InlineData("update", "--all", "--allow-skipped")]
    [InlineData("add", "https://example.org/a/b", "--provider", "svn")]
    [InlineData("pat", "set", "token", "--server")]
    [InlineData("list", "repos", "--server", "x")]
    [InlineData("add", "https://example.org/a/b", "--server", "example.org")]
    public async Task WrongOptionsAreExplained(params string[] args)
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new();
        (int code, string output, string error) = await daemon.RunCliAsync(args);
        Assert.Equal(2, code);
        Assert.Empty(output);
        Assert.NotEmpty(error);
        Assert.DoesNotContain("   at ", error);
    }

    [Fact]
    public async Task PlatformsThatCannotBeReachedHaveTheirOwnExitCode()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess { Offline = true }.StartAsync();
        (int code, JsonElement json, string _) = await RunAsync(daemon, "add", "https://gitlab.com/group/sub/app", "--json");
        Assert.Equal(4, code);
        Assert.Contains("No response from GitLab", json.GetProperty("error").GetString());
        Assert.Equal(2, (await RunAsync(daemon, "add", "not a link", "--json")).Code);
        Assert.Equal(2, (await RunAsync(daemon, "check", "--json", "--dry-run")).Code);
    }
}

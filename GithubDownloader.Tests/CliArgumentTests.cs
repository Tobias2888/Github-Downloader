using System.Collections.ObjectModel;
using GithubDownloader.Cli;
using GithubDownloader.Cli.Args;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;
using Xunit;

namespace GithubDownloader.Tests;

[Collection("Repository dragging")]
public sealed class CliArgumentTests : IDisposable
{
    private readonly ObservableCollection<Repo> _previousRepos = UpdateManager.Repos;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghd-cli-test-" + Guid.NewGuid().ToString("N"));
    private readonly Repo _repo = new() { Url = "", Name = "owner/app", Tags = ["latest", "v1", "v2"] };
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private int _saves;

    public CliArgumentTests()
    {
        Directory.CreateDirectory(_root);
        UpdateManager.Repos = [_repo];
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1")]
    [InlineData("99999999999")]
    [InlineData("")]
    public void InvalidRepoIdsAreRejectedWithoutThrowing(string value)
    {
        bool parsed = CliArgs.TryParseRepoId(value, _error, out int _);

        Assert.False(parsed);
        Assert.Contains("repo id", _error.ToString());
    }

    [Fact]
    public void ValidRepoIdIsAccepted()
    {
        Assert.True(CliArgs.TryParseRepoId("0", _error, out int repoId));
        Assert.Equal(0, repoId);
        Assert.Empty(_error.ToString());
    }

    [Theory]
    [InlineData("repo", "x")]
    [InlineData("repo", "7")]
    [InlineData("repo", "0", "set-asset", "foo")]
    [InlineData("repo", "0", "set-asset", "0")]
    public void RepoCommandRejectsBadIdsWithUsageExitCode(params string[] args)
    {
        Assert.Equal(CliArgs.Usage, ArgRepo.Execute(args, _output, _error, Save));
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void UnknownRepoSubcommandIsReported()
    {
        int result = ArgRepo.Execute(["repo", "0", "set-typo"], _output, _error, Save);

        Assert.Equal(CliArgs.Usage, result);
        Assert.Contains("set-typo", _error.ToString());
    }

    [Fact]
    public void SetVersionRejectsUnknownTag()
    {
        int result = ArgRepo.Execute(["repo", "0", "set-version", "v9"], _output, _error, Save);

        Assert.Equal(CliArgs.Usage, result);
        Assert.Equal("latest", _repo.TargetTag);
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void SetVersionAcceptsKnownTag()
    {
        int result = ArgRepo.Execute(["repo", "0", "set-version", "v1"], _output, _error, Save);

        Assert.Equal(CliArgs.Success, result);
        Assert.Equal("v1", _repo.TargetTag);
        Assert.Equal(1, _saves);
    }

    [Fact]
    public void SetDownloadPathStoresAnAbsolutePath()
    {
        string previousDirectory = Environment.CurrentDirectory;
        Directory.CreateDirectory(Path.Combine(_root, "downloads"));
        try
        {
            Environment.CurrentDirectory = _root;
            int result = ArgRepo.Execute(["repo", "0", "set-downloadpath", "downloads"], _output, _error, Save);

            Assert.Equal(CliArgs.Success, result);
            Assert.Equal(Path.Combine(_root, "downloads"), _repo.DownloadPath);
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }

    [Fact]
    public void ListVersionsUsageNamesVersions()
    {
        int result = ArgList.Execute(["list", "versions"], _output, _error);

        Assert.Equal(CliArgs.Usage, result);
        Assert.Contains("list versions", _error.ToString());
    }

    [Theory]
    [InlineData("assets")]
    [InlineData("versions")]
    public void ListRejectsBadRepoIds(string kind)
    {
        Assert.Equal(CliArgs.Usage, ArgList.Execute(["list", kind, "nope"], _output, _error));
    }

    [Theory]
    [InlineData("update", true)]
    [InlineData("reinstall", true)]
    [InlineData("list", false)]
    [InlineData("check", false)]
    [InlineData("repo", false)]
    [InlineData("add", false)]
    [InlineData("remove", false)]
    public void OnlyDownloadingCommandsClearTheSharedCache(string command, bool clears)
    {
        Assert.Equal(clears, GithubDownloader.Cli.Program.UsesDownloadCache(command));
    }

    [Fact]
    public void PatTokenFromArgumentIsStillAccepted()
    {
        string? token = ArgPat.ReadToken(["pat", "set", "ghp_arg"], false, TextReader.Null, _ => throw new InvalidOperationException());

        Assert.Equal("ghp_arg", token);
    }

    [Fact]
    public void PatTokenIsReadFromPipedStdin()
    {
        using StringReader input = new("  ghp_piped  \n");

        string? token = ArgPat.ReadToken(["pat", "set"], true, input, _ => throw new InvalidOperationException());

        Assert.Equal("ghp_piped", token);
    }

    [Fact]
    public void PatTokenIsPromptedForOnATerminal()
    {
        string? prompt = null;

        string? token = ArgPat.ReadToken(["pat", "set"], false, TextReader.Null, text => { prompt = text; return "ghp_typed"; });

        Assert.Equal("ghp_typed", token);
        Assert.Equal(ArgPat.Prompt, prompt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyPatTokenIsRejected(string? entered)
    {
        Assert.Null(ArgPat.ReadToken(["pat", "set"], false, TextReader.Null, _ => entered));
    }

    private void Save() => _saves++;

    public void Dispose()
    {
        UpdateManager.Repos = _previousRepos;
        Directory.Delete(_root, recursive: true);
    }
}

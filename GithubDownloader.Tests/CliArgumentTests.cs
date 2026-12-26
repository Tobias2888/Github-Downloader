using GithubDownloader.Cli;
using GithubDownloader.Cli.Args;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class CliArgumentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghd-cli-test-" + Guid.NewGuid().ToString("N"));
    private readonly Repo _repo = new() { Url = "", Name = "owner/app", Tags = ["latest", "v1", "v2"] };
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly List<UpdateRepoRequest> _changes = [];
    private readonly Repo[] _repos;

    public CliArgumentTests()
    {
        Directory.CreateDirectory(_root);
        _repos = [_repo];
    }

    [Theory]
    [InlineData("abc", CliArgs.Usage)]
    [InlineData("-1", CliArgs.Usage)]
    [InlineData("1", CliArgs.NotFound)]
    [InlineData("99999999999", CliArgs.NotFound)]
    [InlineData("r00000000", CliArgs.NotFound)]
    [InlineData("", CliArgs.Usage)]
    public void InvalidRepoIdsAreRejectedWithoutThrowing(string value, int expected)
    {
        bool parsed = CliArgs.TryFindRepo(value, _repos, _error, out Repo? _, out int exitCode);

        Assert.False(parsed);
        Assert.Equal(expected, exitCode);
        Assert.Contains("repo id", _error.ToString());
    }

    [Fact]
    public void PositionsAndPermanentIdsAreAccepted()
    {
        Repo other = new() { Url = "", Name = "owner/app", Id = "r1234abcd" };
        foreach ((string value, Repo expected) in new[] { ("0", _repo), ("1", other), ("r1234abcd", other), ("R1234ABCD", other) })
        {
            Assert.True(CliArgs.TryFindRepo(value, [_repo, other], _error, out Repo? found, out int _));
            Assert.Same(expected, found);
        }
        Assert.Empty(_error.ToString());
    }

    [Theory]
    [InlineData("repo", "x")]
    [InlineData("repo", "0", "set-asset", "foo")]
    [InlineData("repo", "0", "set-asset", "0")]
    public async Task RepoCommandRejectsBadIdsWithUsageExitCode(params string[] args)
    {
        Assert.Equal(CliArgs.Usage, await ArgRepo.ExecuteAsync(args, _repos, ChangeAsync, new CliOutput(_output, _error)));
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task UnknownRepoSubcommandIsReported()
    {
        int result = await ArgRepo.ExecuteAsync(["repo", "0", "set-typo"], _repos, ChangeAsync, new CliOutput(_output, _error));

        Assert.Equal(CliArgs.Usage, result);
        Assert.Contains("set-typo", _error.ToString());
    }

    [Fact]
    public async Task SetVersionRejectsUnknownTag()
    {
        int result = await ArgRepo.ExecuteAsync(["repo", "0", "set-version", "v9"], _repos, ChangeAsync, new CliOutput(_output, _error));

        Assert.Equal(CliArgs.Usage, result);
        Assert.Equal("latest", _repo.TargetTag);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task SetVersionAcceptsKnownTag()
    {
        int result = await ArgRepo.ExecuteAsync(["repo", "0", "set-version", "v1"], _repos, ChangeAsync, new CliOutput(_output, _error));

        Assert.Equal(CliArgs.Success, result);
        Assert.Equal("v1", _changes[0].TargetTag);
        Assert.Single(_changes);
    }

    [Fact]
    public async Task SetDownloadPathStoresAnAbsolutePath()
    {
        string previousDirectory = Environment.CurrentDirectory;
        Directory.CreateDirectory(Path.Combine(_root, "downloads"));
        try
        {
            Environment.CurrentDirectory = _root;
            int result = await ArgRepo.ExecuteAsync(["repo", "0", "set-downloadpath", "downloads"], _repos, ChangeAsync, new CliOutput(_output, _error));

            Assert.Equal(CliArgs.Success, result);
            Assert.Equal(Path.Combine(_root, "downloads"), Assert.Single(_changes).DownloadPath);
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }

    [Fact]
    public async Task EmptyPathsAreRejectedWithoutThrowing()
    {
        Assert.Equal(CliArgs.Usage, await ArgRepo.ExecuteAsync(["repo", "0", "set-downloadpath", ""], _repos, ChangeAsync, new CliOutput(_output, _error)));
        Assert.Equal(CliArgs.Usage, await ArgInstallLocal.ExecuteAsync(["install-local", ""], new CliOutput(_output, _error),
            () => throw new InvalidOperationException("Must not connect.")));
        Assert.Empty(_changes);
        Assert.Contains("The path is empty.", _error.ToString());
    }

    [Fact]
    public void ListVersionsUsageNamesVersions()
    {
        int result = ArgList.Execute(["list", "versions"], _repos, new CliOutput(_output, _error));

        Assert.Equal(CliArgs.Usage, result);
        Assert.Contains("list versions", _error.ToString());
    }

    [Theory]
    [InlineData("assets")]
    [InlineData("versions")]
    public void ListRejectsBadRepoIds(string kind)
    {
        Assert.Equal(CliArgs.Usage, ArgList.Execute(["list", kind, "nope"], _repos, new CliOutput(_output, _error)));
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

    private Task<Repo> ChangeAsync(Repo repo, UpdateRepoRequest request)
    {
        _changes.Add(request);
        return Task.FromResult(repo);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }
}

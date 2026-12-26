using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using GithubDownloader.Cli.Args;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Cli;

/// <summary>
/// Where a command writes. With --json, standard output only gets one JSON object at the end; everything meant for
/// people goes to standard error.
/// </summary>
internal sealed class CliOutput
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly TextWriter _output;
    private readonly StringBuilder _errors = new();
    private readonly Dictionary<string, object?> _results = [];

    internal CliOutput(TextWriter output, TextWriter error, bool json = false)
    {
        _output = output;
        IsJson = json;
        Text = json ? error : output;
        Error = json ? new RecordingWriter(error, _errors) : error;
    }

    internal bool IsJson { get; }
    /// <summary>Progress and results for people.</summary>
    internal TextWriter Text { get; }
    /// <summary>Why the command failed.</summary>
    internal TextWriter Error { get; }

    /// <summary>Adds a value to the JSON result.</summary>
    internal void Set(string name, object? value) => _results[name] = value;

    /// <summary>Writes the JSON result. The exit code and the error are always part of it.</summary>
    internal int Finish(int exitCode)
    {
        if (!IsJson) return exitCode;
        string error = _errors.ToString().Trim();
        Dictionary<string, object?> result = new()
        {
            ["exitCode"] = exitCode, ["error"] = exitCode == CliArgs.Success ? null : error.Length > 0 ? error : "The command failed."
        };
        foreach ((string name, object? value) in _results) result[name] = value;
        _output.WriteLine(JsonSerializer.Serialize(result, Options));
        return exitCode;
    }

    private sealed class RecordingWriter(TextWriter target, StringBuilder record) : TextWriter
    {
        public override Encoding Encoding => target.Encoding;

        public override void Write(char value)
        {
            target.Write(value);
            record.Append(value);
        }

        public override void Write(string? value)
        {
            target.Write(value);
            record.Append(value);
        }

        public override void WriteLine(string? value) => Write(value + "\n");
        public override void Flush() => target.Flush();
    }
}

/// <summary>A repository in the JSON output.</summary>
internal sealed record CliRepository(string Id, int Position, string Name, string Provider, string WebUrl, string Description,
    string InstalledVersion, string OfferedVersion, bool UpdateAvailable, bool OfferedVersionSkipped, string ReleaseDate,
    string SelectedVersion, string Channel, List<string> SkippedVersions, bool ExcludedFromUpdateAll,
    string DownloadPath, string AssetRule, string SelectedAsset, string AssetStatus)
{
    internal static CliRepository From(Repo repo, int position) => new(repo.Id, position, repo.Name, repo.Provider.ToString().ToLowerInvariant(), repo.GitHubLink, repo.Description,
        repo.CurrentVersion, repo.Tag, repo.HasUpdate, repo.IsOfferedVersionSkipped, repo.ReleaseDate,
        repo.TargetTag, repo.IncludePrereleases ? "prerelease" : "stable", repo.SkippedTags, repo.ExcludedFromDownloadAll,
        repo.DownloadPath, repo.AssetRule, repo.SelectedAssetName, repo.AssetSelectionStatus);
}

internal sealed record CliAsset(int Index, string Name, bool Selected);

internal sealed record CliVersion(string Version, bool Selected, bool Installed, bool Skipped);

/// <summary>What a command did with one repository, in the JSON output.</summary>
/// <param name="CheckError">Why the newest release is not known.</param>
internal sealed record CliItemResult(string Id, string Name, HistoryStatus Status, string? Message, string? CheckError,
    string InstalledVersion, string OfferedVersion, bool UpdateAvailable)
{
    /// <param name="repos">The repositories after the job; the results are given in their order.</param>
    internal static List<CliItemResult> From(JobResponse job, IReadOnlyList<Repo> repos, JobResponse? check = null) =>
        job.Results.OrderBy(item => repos.TakeWhile(repo => repo.Id != item.RepoId).Count()).Select(item =>
    {
        Repo? repo = repos.FirstOrDefault(candidate => candidate.Id == item.RepoId);
        bool isCheck = job.Kind == JobKinds.Search;
        string? checkError = (isCheck ? item : check?.Results.FirstOrDefault(result => result.RepoId == item.RepoId)) is { Status: HistoryStatus.Failed } failed
            ? failed.Message ?? "The check failed." : null;
        string? message = isCheck ? null : item.Message ?? (item.Status != HistoryStatus.Skipped || repo is null ? null
            : repo.ExcludedFromDownloadAll && !repo.IsUpToDate ? "Excluded from updating all repositories." : "Already up to date.");
        return new CliItemResult(item.RepoId, item.Name, item.Status, message, checkError, repo?.CurrentVersion ?? "", repo?.Tag ?? item.Tag, repo?.HasUpdate ?? false);
    }).ToList();
}

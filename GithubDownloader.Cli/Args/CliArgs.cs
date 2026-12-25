using System.Globalization;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Cli.Args;

internal static class CliArgs
{
    internal const int Success = 0;
    internal const int Failure = 1;
    internal const int Usage = 2;

    /// <summary>
    /// Parses a repository id and checks that it names a tracked repository.
    /// Writes an error and returns false for non-numeric, negative or out-of-range values.
    /// </summary>
    internal static bool TryParseRepoId(string value, IReadOnlyList<Repo> repos, TextWriter error, out int repoId) =>
        TryParseIndex(value, repos.Count, "repo id", $"{AppInfo.CliName} list repos", error, out repoId);

    internal static bool TryParseIndex(string value, int count, string label, string listCommand,
        TextWriter error, out int index)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out index))
        {
            error.WriteLine($"Invalid {label} '{value}'. Run {listCommand} to see valid ids.");
            return false;
        }

        if (index >= count)
        {
            error.WriteLine($"{label} {index} out of range. Run {listCommand} to see valid ids.");
            return false;
        }

        return true;
    }

    /// <summary>Makes a path absolute, because the daemon runs in another folder.</summary>
    internal static bool TryGetFullPath(string value, TextWriter error, out string path)
    {
        path = value.Length == 0 ? "" : Path.GetFullPath(value);
        if (path.Length > 0) return true;
        error.WriteLine("The path is empty.");
        return false;
    }

    internal static int UnknownCommand(string command, TextWriter error)
    {
        error.WriteLine($"Unknown command '{command}'. Run {AppInfo.CliName} --help for usage.");
        return Usage;
    }

    internal static int MissingArgument(string usage, TextWriter error)
    {
        error.WriteLine($"Usage: {AppInfo.CliName} {usage}");
        return Usage;
    }
}

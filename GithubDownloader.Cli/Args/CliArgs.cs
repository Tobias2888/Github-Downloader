using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Repositories;

namespace GithubDownloader.Cli.Args;

internal static class CliArgs
{
    // Part of the documented interface: scripts depend on these numbers.
    internal const int Success = 0;
    internal const int Failure = 1;
    internal const int Usage = 2;
    internal const int NotFound = 3;
    internal const int ProviderFailure = 4;

    /// <summary>
    /// Finds a tracked repository by its permanent ID or its position in the list. Writes an error if there is none.
    /// </summary>
    internal static bool TryFindRepo(string value, IReadOnlyList<Repo> repos, TextWriter error, [NotNullWhen(true)] out Repo? repo, out int exitCode)
    {
        string id = value.ToLowerInvariant();
        bool isPosition = value.Length > 0 && value.All(char.IsAsciiDigit);
        repo = isPosition ? int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int position) ? repos.ElementAtOrDefault(position) : null
            : repos.FirstOrDefault(candidate => candidate.Id == id && id.Length > 0);
        exitCode = repo is not null ? Success : isPosition || RepositoryIds.IsValid(id) ? NotFound : Usage;
        if (repo is not null) return true;
        error.WriteLine((exitCode == NotFound ? $"There is no repository with the repo id {value}." : $"Invalid repo id '{value}'.")
            + $" Run {AppInfo.CliName} list repos to see valid ids.");
        return false;
    }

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

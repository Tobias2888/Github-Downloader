using System.Text.RegularExpressions;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Repositories;

/// <summary>
/// Gives every entry of the repository list an ID that stays the same when entries are sorted or removed. It starts
/// with a letter, so that it cannot be mistaken for a position in the list.
/// </summary>
public static class RepositoryIds
{
    private static readonly Regex Format = new(@"\Ar[0-9a-f]{8}\z", RegexOptions.Compiled);

    public static bool IsValid(string? id) => id is not null && Format.IsMatch(id);

    /// <param name="previous">Entries that are being replaced; the same repository keeps its ID if the new entry has none.</param>
    /// <returns>Whether an entry got a new ID.</returns>
    internal static bool Ensure(IReadOnlyCollection<Repo> repos, IEnumerable<Repo>? previous = null)
    {
        HashSet<string> used = [];
        List<Repo> missing = [];
        foreach (Repo repo in repos)
            if (!IsValid(repo.Id) || !used.Add(repo.Id)) missing.Add(repo);
        if (missing.Count == 0) return false;

        Repo[] known = previous?.ToArray() ?? [];
        foreach (Repo repo in missing)
        {
            string id = known.FirstOrDefault(old => old.Url == repo.Url && IsValid(old.Id) && !used.Contains(old.Id))?.Id ?? "";
            while (id.Length == 0 || !used.Add(id)) id = "r" + Guid.NewGuid().ToString("N")[..8];
            repo.Id = id;
        }
        return true;
    }
}

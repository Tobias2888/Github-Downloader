using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GithubDownloader.Core.Repositories;

/// <summary>Names of files and folders for repositories. Those on GitHub keep the ones they have always had.</summary>
public static class RepositoryNames
{
    /// <summary>GitHub repositories are named owner/name; all others start with their server.</summary>
    internal static bool IsOnGitHub(string name) => name.Count(character => character == '/') == 1;

    /// <summary>
    /// A single file name. The hash keeps apart what looks the same without slashes, such as group/sub-app and
    /// group-sub/app, because installing one must not replace the other.
    /// </summary>
    internal static string ToFileName(string name)
    {
        if (IsOnGitHub(name)) return name.Replace('/', '-');
        string readable = Regex.Replace(name, "[^A-Za-z0-9.-]+", "-").Trim('-', '.');
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant()))).ToLowerInvariant()[..8];
        return $"{readable[..Math.Min(readable.Length, 100)]}-{hash}";
    }

    /// <summary>The menu entry of an app from a release archive, or null if the name cannot be used.</summary>
    public static string? ArchiveEntryFileName(string name)
    {
        if (name.Length > 180) return null;
        // AppImages use the plain name, so that changing the kind of installation does not remove the new entry.
        if (!IsOnGitHub(name)) return name.Contains('/') ? $"archive_{ToFileName(name).ToLowerInvariant()}.desktop" : null;
        // Owners cannot contain underscores, so the owner/repository boundary stays unambiguous.
        return Regex.IsMatch(name, @"\A[A-Za-z0-9-]+/[A-Za-z0-9._-]+\z") ? name.ToLowerInvariant().Replace('/', '_') + ".desktop" : null;
    }
}

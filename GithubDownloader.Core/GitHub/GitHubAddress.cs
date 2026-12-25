using System.Text.RegularExpressions;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.GitHub;

/// <summary>Decides which addresses belong to GitHub. Repository addresses can come from an imported file.</summary>
internal static class GitHubAddress
{
    private const string ApiHost = "api.github.com";
    private static readonly Regex RepositoryPath = new("^/repos/[^/]+/[^/]+(/releases/latest)?$", RegexOptions.Compiled);

    /// <summary>Whether the access token may be sent there: only to GitHub's API, and only encrypted.</summary>
    internal static bool MayReceiveToken(Uri? address) => IsHttps(address) && HasHost(address!, ApiHost);

    /// <exception cref="InvalidDataException">A repository or one of its downloads is not on GitHub.</exception>
    internal static void EnsureOnGitHub(IEnumerable<Repo> repos)
    {
        foreach (Repo repo in repos)
            if (!IsRepository(repo.Url) || !repo.DownloadUrls.All(url => string.IsNullOrEmpty(url) || IsDownload(url)))
                throw new InvalidDataException($"The address of {repo.Name} does not belong to GitHub. Nothing was imported.");
    }

    internal static bool IsRepository(string? address) => Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
        && MayReceiveToken(uri) && uri.Query.Length == 0 && uri.Fragment.Length == 0 && RepositoryPath.IsMatch(uri.AbsolutePath);

    internal static bool IsDownload(string? address) => Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
        && IsHttps(uri) && (HasHost(uri, ApiHost) || HasHost(uri, "github.com"));

    private static bool IsHttps(Uri? address) => address is { IsAbsoluteUri: true, IsDefaultPort: true, UserInfo.Length: 0 }
        && address.Scheme == Uri.UriSchemeHttps;

    private static bool HasHost(Uri address, string host) => address.Host.Equals(host, StringComparison.OrdinalIgnoreCase);
}

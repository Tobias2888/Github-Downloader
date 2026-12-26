using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Providers;

/// <summary>A repository on one server. Its <see cref="Url"/> identifies it in the saved configuration and the API.</summary>
/// <param name="Path">owner/name, or for GitLab a path of any depth such as group/subgroup/project.</param>
public sealed record RepositoryAddress(ProviderInstance Instance, string Path)
{
    private const string LatestRelease = "/releases/latest";
    private const string GitLabProjects = "/api/v4/projects/";
    private const string GiteaRepos = "/api/v1/repos/";
    // All platforms only allow these characters, so the address never needs escaping.
    private static readonly Regex Segment = new(@"^[A-Za-z0-9_.\-]+$", RegexOptions.Compiled);

    /// <summary>GitHub's form is the one that all versions of the app have saved.</summary>
    public string Url => Instance.Kind switch
    {
        ProviderKind.GitHub => $"{Instance.ApiUrl}/repos/{Path}{LatestRelease}",
        ProviderKind.GitLab => $"{Instance.ApiUrl}/projects/{Path}",
        _ => $"{Instance.ApiUrl}/repos/{Path}"
    };

    public string Name => Instance.NameOf(Path);
    public string WebUrl => $"{Instance.BaseUrl}/{Path}";

    /// <param name="kind">Only tells Gitea and Forgejo apart; everything else follows from the address.</param>
    public static bool TryParse(string? url, ProviderKind kind, [NotNullWhen(true)] out RepositoryAddress? address)
    {
        address = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        string origin = uri.GetLeftPart(UriPartial.Authority);
        string path = uri.AbsolutePath;
        if (origin == ProviderInstance.GitHub.ApiUrl)
        {
            if (path.EndsWith(LatestRelease, StringComparison.Ordinal)) path = path[..^LatestRelease.Length];
            return path.StartsWith("/repos/", StringComparison.Ordinal) && TryCreate(ProviderInstance.GitHub, path["/repos/".Length..], out address);
        }

        foreach ((string marker, ProviderKind markerKind) in new[]
                 { (GitLabProjects, ProviderKind.GitLab), (GiteaRepos, kind == ProviderKind.Forgejo ? kind : ProviderKind.Gitea) })
        {
            int index = path.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0) return TryCreate(new ProviderInstance(markerKind, origin + path[..index]), path[(index + marker.Length)..], out address);
        }
        return false;
    }

    public static bool TryCreate(ProviderInstance instance, string path, [NotNullWhen(true)] out RepositoryAddress? address)
    {
        string[] segments = path.Split('/');
        bool valid = (instance.Kind == ProviderKind.GitLab ? segments.Length >= 2 : segments.Length == 2)
            && segments.All(segment => Segment.IsMatch(segment) && segment is not ("." or ".."));
        address = valid ? new RepositoryAddress(instance, path) : null;
        return valid;
    }

    /// <summary>
    /// Where a tracked repository is now. Its name follows a rename on the server, while its saved address stays the
    /// same; asking for the old one would be redirected, and a redirected request loses the access token.
    /// </summary>
    internal static RepositoryAddress? Of(Repo repo)
    {
        if (!TryParse(repo.Url, repo.Provider, out RepositoryAddress? saved))
            return TryCreate(ProviderInstance.GitHub, repo.Name, out RepositoryAddress? named) ? named : null;
        string prefix = saved.Instance.NameOf("");
        return repo.Name.StartsWith(prefix, StringComparison.Ordinal)
            && TryCreate(saved.Instance, repo.Name[prefix.Length..], out RepositoryAddress? current) ? current : saved;
    }

    /// <summary>Checks repositories from a file that may come from someone else.</summary>
    /// <exception cref="InvalidDataException">The address of a repository or of one of its downloads cannot be used.</exception>
    internal static void EnsureSupported(IEnumerable<Repo> repos)
    {
        foreach (Repo repo in repos)
            if (!TryParse(repo.Url, repo.Provider, out RepositoryAddress? address)
                || !repo.DownloadUrls.All(url => string.IsNullOrEmpty(url) || IsDownload(url, address.Instance)))
                throw new InvalidDataException($"The address of {repo.Name} does not belong to a supported platform. Nothing was imported.");
    }

    /// <summary>GitHub hosts all assets itself. GitLab releases may link to files anywhere.</summary>
    private static bool IsDownload(string url, ProviderInstance instance)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.UserInfo.Length > 0) return false;
        return instance.Kind == ProviderKind.GitHub
            ? instance.Contains(uri) || uri is { Scheme: "https", IsDefaultPort: true } && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            : uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp;
    }
}

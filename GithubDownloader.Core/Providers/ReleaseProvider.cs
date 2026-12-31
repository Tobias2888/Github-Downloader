using System.Text.Json;
using System.Text.Json.Serialization;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Providers;

/// <param name="Path">Its current path on the server, which differs from the requested one after a rename.</param>
internal sealed record RepositoryDetails(string Path, string Description, string WebUrl);

internal sealed record ReleaseAsset(string Name, string Url);

/// <param name="IsDraft">Not published; never offered.</param>
/// <param name="AssetNote">Why files are missing from the list, or empty.</param>
internal sealed record Release(string Tag, string Notes, string PublishedAt, bool IsDraft, bool IsPrerelease, IReadOnlyList<ReleaseAsset> Assets, string AssetNote = "");

/// <summary>What differs between platforms: where to ask, and how to read the answer. All parsers throw <see cref="JsonException"/>.</summary>
internal abstract class ReleaseProvider
{
    internal const int PageSize = 100;

    private static readonly ReleaseProvider GitHub = new GitHubProvider();
    private static readonly ReleaseProvider GitLab = new GitLabProvider();
    private static readonly ReleaseProvider Gitea = new GiteaProvider();

    internal static ReleaseProvider For(ProviderInstance instance) => instance.Kind switch
    {
        ProviderKind.GitHub => GitHub,
        ProviderKind.GitLab => GitLab,
        _ => Gitea
    };

    internal abstract string RepositoryUrl(RepositoryAddress address);
    internal virtual string ReleasesUrl(RepositoryAddress address, int page) =>
        $"{RepositoryUrl(address)}/releases?per_page={PageSize}{(page == 1 ? "" : $"&page={page}")}";
    internal abstract string ReleaseUrl(RepositoryAddress address, string tag);
    /// <summary>Where to ask for the release that the maintainers marked as the latest, or null if the platform has no such mark.</summary>
    internal virtual string? LatestReleaseUrl(RepositoryAddress address) => null;
    internal abstract RepositoryDetails? ParseRepository(string json);
    internal abstract Release? ParseRelease(string json);
    internal abstract IReadOnlyList<Release>? ParseReleases(string json);

    /// <summary>Asset names become file names, and a self-hosted server can send anything.</summary>
    internal static string SafeFileName(string? name)
    {
        string file = (name ?? "").Replace('\\', '/').Split('/')[^1].Trim();
        file = string.Concat(file.Select(character => char.IsControl(character) || "<>:\"|?*".Contains(character) ? '_' : character));
        return file.Trim('.').Length == 0 ? "" : file;
    }

    /// <summary>GitHub's format, which Gitea and Forgejo use too.</summary>
    private abstract class GitHubFormat : ReleaseProvider
    {
        internal override string RepositoryUrl(RepositoryAddress address) => $"{address.Instance.ApiUrl}/repos/{address.Path}";
        internal override string ReleaseUrl(RepositoryAddress address, string tag) => $"{RepositoryUrl(address)}/releases/tags/{Uri.EscapeDataString(tag)}";

        internal override RepositoryDetails? ParseRepository(string json) =>
            JsonSerializer.Deserialize<RepoResponse>(json) is RepoResponse repo && !string.IsNullOrWhiteSpace(repo.full_name)
                ? new RepositoryDetails(repo.full_name, repo.description ?? "", repo.html_url) : null;

        internal override Release? ParseRelease(string json) =>
            JsonSerializer.Deserialize<Response>(json) is Response release ? Convert(release) : null;

        internal override IReadOnlyList<Release>? ParseReleases(string json) =>
            JsonSerializer.Deserialize<List<Response>>(json)?.Select(Convert).ToList();

        protected abstract string AssetUrl(Assets asset);

        private Release Convert(Response release)
        {
            List<ReleaseAsset> assets = [];
            int skipped = 0;
            foreach (Assets asset in release.assets ?? [])
            {
                string name = SafeFileName(asset.name);
                string url = AssetUrl(asset) ?? "";
                if (name.Length > 0 && url.Length > 0) assets.Add(new ReleaseAsset(name, url));
                else skipped++;
            }
            return new Release(release.tag_name, release.body ?? "", release.published_at ?? "", release.draft, release.prerelease, assets,
                skipped == 0 ? "" : $"Not shown: {skipped} {(skipped == 1 ? "asset" : "assets")} without a usable file name or address.");
        }
    }

    private sealed class GitHubProvider : GitHubFormat
    {
        internal override string LatestReleaseUrl(RepositoryAddress address) => $"{RepositoryUrl(address)}/releases/latest";

        // The API address also works for private repositories.
        protected override string AssetUrl(Assets asset) => asset.url;
    }

    private sealed class GiteaProvider : GitHubFormat
    {
        internal override string ReleasesUrl(RepositoryAddress address, int page) =>
            $"{RepositoryUrl(address)}/releases?limit={PageSize}{(page == 1 ? "" : $"&page={page}")}";

        // There is no API address for the file itself; the web address accepts the token too.
        protected override string AssetUrl(Assets asset) => asset.browser_download_url;
    }

    private sealed class GitLabProvider : ReleaseProvider
    {
        // GitLab wants the whole path as one part of the address: group%2Fsubgroup%2Fproject.
        internal override string RepositoryUrl(RepositoryAddress address) => $"{address.Instance.ApiUrl}/projects/{Uri.EscapeDataString(address.Path)}";
        internal override string ReleaseUrl(RepositoryAddress address, string tag) => $"{RepositoryUrl(address)}/releases/{Uri.EscapeDataString(tag)}";

        internal override RepositoryDetails? ParseRepository(string json) =>
            JsonSerializer.Deserialize<GitLabProject>(json) is { Path.Length: > 0 } project
                ? new RepositoryDetails(project.Path, project.Description ?? "", project.WebUrl ?? "") : null;

        internal override Release? ParseRelease(string json) =>
            JsonSerializer.Deserialize<GitLabRelease>(json) is GitLabRelease release ? Convert(release) : null;

        internal override IReadOnlyList<Release>? ParseReleases(string json) =>
            JsonSerializer.Deserialize<List<GitLabRelease>>(json)?.Select(Convert).ToList();

        private static Release Convert(GitLabRelease release)
        {
            List<ReleaseAsset> assets = [];
            int skipped = 0;
            foreach (GitLabLink link in release.Assets?.Links ?? [])
            {
                string name = FileNameOf(link);
                if (name.Length > 0 && assets.All(asset => asset.Name != name)) assets.Add(new ReleaseAsset(name, link.Url!));
                else skipped++;
            }
            string note = skipped > 0 ? $"Not shown: {skipped} {(skipped == 1 ? "link" : "links")} of this GitLab release to web pages, container images or duplicates, which cannot be downloaded as a file."
                : assets.Count == 0 ? "This GitLab release has no downloadable files. GitLab's automatic source archives are not offered." : "";
            // GitLab has no pre-releases, only releases that are announced for a later date.
            return new Release(release.TagName ?? "", release.Description ?? "", release.ReleasedAt ?? "", false, release.IsUpcoming, assets, note);
        }

        /// <summary>
        /// GitLab releases hold links with a free title instead of files. The title is used if it looks like a file
        /// name, otherwise the end of the address. Empty if the link does not lead to a file.
        /// </summary>
        private static string FileNameOf(GitLabLink link)
        {
            if (link.Type is "image" or "runbook" || !Uri.TryCreate(link.Url, UriKind.Absolute, out Uri? url)
                || url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) return "";
            string title = SafeFileName(link.Name);
            string fromUrl = SafeFileName(Uri.UnescapeDataString(url.AbsolutePath));
            if (LooksLikeFile(title)) return title;
            if (LooksLikeFile(fromUrl)) return fromUrl;
            // Programs often have no extension. Uploads and packages are files in any case.
            return link.Type == "package" || url.AbsolutePath.Contains("/uploads/", StringComparison.Ordinal)
                || url.AbsolutePath.Contains("/packages/generic/", StringComparison.Ordinal) ? fromUrl : "";
        }

        private static bool LooksLikeFile(string name)
        {
            string extension = System.IO.Path.GetExtension(name);
            return extension.Length is > 1 and <= 12 && !name.Contains(' ') && extension.Any(char.IsLetter)
                && extension.ToLowerInvariant() is not (".html" or ".htm" or ".php" or ".md" or ".com" or ".org");
        }

        private sealed record GitLabProject(
            [property: JsonPropertyName("path_with_namespace")] string? Path,
            [property: JsonPropertyName("description")] string? Description,
            [property: JsonPropertyName("web_url")] string? WebUrl);

        private sealed record GitLabRelease(
            [property: JsonPropertyName("tag_name")] string? TagName,
            [property: JsonPropertyName("description")] string? Description,
            [property: JsonPropertyName("released_at")] string? ReleasedAt,
            [property: JsonPropertyName("upcoming_release")] bool IsUpcoming,
            [property: JsonPropertyName("assets")] GitLabAssets? Assets);

        private sealed record GitLabAssets([property: JsonPropertyName("links")] List<GitLabLink>? Links);

        private sealed record GitLabLink(
            [property: JsonPropertyName("name")] string? Name,
            [property: JsonPropertyName("url")] string? Url,
            [property: JsonPropertyName("link_type")] string? Type);
    }
}

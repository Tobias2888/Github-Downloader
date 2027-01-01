using System.Net;
using System.Text.Json;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Repositories;
using LoggerLib;

namespace GithubDownloader.Core.Providers;

/// <summary>Retrieves repository metadata and selects releases without owning application state.</summary>
internal sealed class ReleaseService(Func<string, Task<HttpResponseMessage?>> request)
{
    private readonly Func<string, Task<HttpResponseMessage?>> _request = request;

    /// <param name="kind">The platform, or null to recognize it from the address.</param>
    /// <param name="known">Servers whose platform is already known.</param>
    /// <exception cref="ArgumentException">The address does not name a repository on a supported platform.</exception>
    /// <exception cref="KeyNotFoundException">There is no such repository.</exception>
    /// <exception cref="ProviderException">The platform could not be reached or refused the request.</exception>
    public async Task<Repo> AddRepo(string link, ProviderKind? kind = null, IReadOnlyCollection<ProviderInstance>? known = null)
    {
        _ = Logger.LogI("Adding repository");
        return Create(await new RepositoryLocator(_request, known ?? []).FindAsync(link, kind));
    }

    /// <inheritdoc cref="AddRepo(string, ProviderKind?, IReadOnlyCollection{ProviderInstance}?)"/>
    /// <param name="kind">Without a server, its public one is meant, and without both GitHub.</param>
    public async Task<Repo> AddRepo(string owner, string name, ProviderKind? kind, string? server, IReadOnlyCollection<ProviderInstance>? known = null)
    {
        _ = Logger.LogI("Adding repository by name");
        return Create(await new RepositoryLocator(_request, known ?? []).FindAsync(owner, name, kind, server));
    }

    private static Repo Create((RepositoryAddress Address, RepositoryDetails Details) found)
    {
        (RepositoryAddress address, RepositoryDetails details) = found;
        Repo repo = new()
        {
            Url = address.Url,
            Name = address.Instance.NameOf(details.Path),
            Provider = address.Instance.Kind,
            Description = details.Description,
            GitHubLink = details.WebUrl,
            AssetRule = AssetSelection.GetDefaultRule()
        };
        _ = Logger.LogI("Repository added");
        return repo;
    }

    public async Task UpdateRepoDetails(IEnumerable<Repo> repos)
    {
        _ = Logger.LogI("Updating repo-details");

        foreach (Repo repo in repos.ToArray())
        {
            if (RepositoryAddress.Of(repo) is not RepositoryAddress address)
            {
                _ = Logger.LogE("Repository address is not supported");
                continue;
            }
            ReleaseProvider provider = ReleaseProvider.For(address.Instance);
            using HttpResponseMessage? response = await _request(provider.RepositoryUrl(address));
            if (response is not { IsSuccessStatusCode: true })
            {
                _ = Logger.LogE($"Failed to fetch repository details ({response?.StatusCode.ToString() ?? "no response"})");
                continue;
            }

            RepositoryDetails? details = TryParse(provider.ParseRepository, await response.Content.ReadAsStringAsync());
            if (details is null)
            {
                _ = Logger.LogE("Failed to parse repository details");
                continue;
            }

            repo.Name = address.Instance.NameOf(details.Path);
            repo.Description = details.Description;
            repo.GitHubLink = details.WebUrl;

            if (repo.AssetNames.Count == 0)
            {
                await SearchForUpdates(repo, _ => { }, true);
            }
        }
    }

    private static T? TryParse<T>(Func<string, T?> parse, string json) where T : class
    {
        try { return parse(json); }
        catch (JsonException) { return null; }
    }

    public async Task<bool> SearchForUpdates(IEnumerable<Repo> repos, Action<string> statusText)
    {
        Repo[] snapshot = repos.ToArray();
        _ = Logger.LogI($"Checking for updates (repositories {snapshot.Length})");
        int failed = 0;
        string? firstFailure = null;
        foreach (Repo repo in snapshot)
        {
            statusText($"Checking for {repo.Name}");
            if (!await SearchForUpdates(repo, statusText, true, reason => firstFailure ??= reason)) failed++;
        }
        string summary = $"Update check finished: {snapshot.Length - failed} succeeded, {failed} failed.";
        if (firstFailure is not null) summary += $" First error: {firstFailure}";
        if (failed > 0)
        {
            await Logger.LogW(summary);
            statusText(summary + " Previous release information was kept for failed checks.");
        }
        else
        {
            await Logger.LogI(summary);
            statusText(summary);
        }
        return failed == 0;
    }

    public async Task<bool> SearchForUpdates(Repo repo, Action<string> statusText, bool multiDownload = false, Action<string>? requestFailure = null)
    {
        _ = Logger.LogD("Checking repository for updates");

        if (!multiDownload)
        {
            statusText.Invoke($"Checking for {repo.Name}");
        }

        try
        {
            RepositoryAddress address = RepositoryAddress.Of(repo) ?? throw new ProviderException("Its address does not belong to a supported platform.");
            await RefreshAsync(repo, address, ReleaseProvider.For(address.Instance));
        }
        catch (ProviderException exception)
        {
            await Logger.LogW($"Release check failed: {exception.Message} Previous release information was kept.");
            requestFailure?.Invoke(exception.Message);
            statusText($"Failed to check releases for {repo.Name}. {exception.Message} Previous release information was kept.");
            return false;
        }

        if (!repo.HasRelease) statusText(repo.ReleaseStatus);
        _ = Logger.LogD("Repository release information refreshed");
        return true;
    }

    private async Task RefreshAsync(Repo repo, RepositoryAddress address, ReleaseProvider provider)
    {
        // Pre-releases are never marked as the latest, so that channel goes by date alone.
        Release? marked = repo.TargetTag == "latest" && !repo.IncludePrereleases && provider.LatestReleaseUrl(address) is string latestUrl
            ? await GetReleaseIfAny(address, provider, latestUrl) : null;
        (List<string> tags, Release? release) = await GetReleaseList(repo, address, provider, marked);
        tags.Insert(0, "latest");
        // A pin remains selectable even when it is outside the channel or no longer published.
        if (!tags.Contains(repo.TargetTag)) tags.Add(repo.TargetTag);
        repo.Tags = tags;

        if (repo.TargetTag != "latest") release = await GetReleaseIfAny(address, provider, provider.ReleaseUrl(address, repo.TargetTag));
        if (release is { IsDraft: true }) release = null;

        lock (UpdateManager.RepositoriesLock)
        {
            repo.AssetNote = release?.AssetNote ?? "";
            repo.ReplaceAssets(release?.Assets.Select(asset => asset.Name) ?? [], release?.Assets.Select(asset => asset.Url) ?? []);
            repo.LatestChangelog = release?.Notes ?? "";
            repo.ReleaseDate = release?.PublishedAt ?? "";
            repo.HasRelease = release is not null;
            // Set Tag last: it is a persisted property, so its change triggers SaveRepos()
            // and this writes the whole, fully-updated release state to disk.
            repo.Tag = release?.Tag ?? "";
        }
        if (WindowsSelfUpdate.IsSelfUpdate(repo))
            WindowsSelfUpdate.ReconcileInstalledVersions([repo], AppInfo.Version);
    }

    /// <summary>Returns null if there is no release at the address.</summary>
    private async Task<Release?> GetReleaseIfAny(RepositoryAddress address, ReleaseProvider provider, string url)
    {
        using HttpResponseMessage? response = await _request(url);
        return response is { StatusCode: HttpStatusCode.NotFound } ? null : await ReadAsync(response, address, provider.ParseRelease);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage? response, RepositoryAddress address, Func<string, T?> parse) where T : class
    {
        if (response is not { IsSuccessStatusCode: true }) throw new ProviderException(await ProviderError.DescribeAsync(response, address.Instance));
        return TryParse(parse, await response.Content.ReadAsStringAsync()) ?? throw new ProviderException(ProviderError.InvalidAnswer(address.Instance));
    }

    private static DateTimeOffset PublicationOf(Release release) =>
        DateTimeOffset.TryParse(release.PublishedAt, out DateTimeOffset published) ? published : DateTimeOffset.MinValue;

    /// <summary>The selectable tags, and the latest release that the user has not skipped.</summary>
    /// <param name="marked">
    /// The release that the maintainers marked as the latest. If the user skipped it, the newest one before it is
    /// chosen: later ones were left unmarked on purpose. Without a mark, the newest of all is the latest.
    /// </param>
    private async Task<(List<string> Tags, Release? Latest)> GetReleaseList(Repo repo, RepositoryAddress address, ReleaseProvider provider, Release? marked)
    {
        List<string> tags = [];
        bool useMarked = marked is not null && !repo.IsSkipped(marked.Tag);
        DateTimeOffset newestAllowed = marked is null ? DateTimeOffset.MaxValue : PublicationOf(marked);
        Release? latest = useMarked ? marked : null;
        DateTimeOffset latestPublished = DateTimeOffset.MinValue;
        for (int page = 1; ; page++)
        {
            using HttpResponseMessage? response = await _request(provider.ReleasesUrl(address, page));
            IReadOnlyList<Release> items = await ReadAsync(response, address, provider.ParseReleases);
            // Keep only selectable tags and the newest release while traversing pages. Release
            // descriptions can be large, and retaining every full response can exhaust memory.
            foreach (Release release in items)
            {
                if (release.IsDraft || (!repo.IncludePrereleases && release.IsPrerelease)) continue;

                tags.Add(release.Tag);
                if (useMarked || repo.IsSkipped(release.Tag)) continue;
                DateTimeOffset published = PublicationOf(release);
                if (published <= newestAllowed && (latest is null || published > latestPublished))
                {
                    latest = release;
                    latestPublished = published;
                }
            }

            // Search every page: no platform guarantees that its order is that of publication.
            bool hasNext = response!.Headers.TryGetValues("Link", out IEnumerable<string>? links)
                && links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal));
            if (!hasNext && items.Count < ReleaseProvider.PageSize) return (tags.Distinct().ToList(), latest);
        }
    }
}

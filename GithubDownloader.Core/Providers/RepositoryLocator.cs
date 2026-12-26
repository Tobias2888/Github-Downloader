using System.Net;
using System.Text.Json;

namespace GithubDownloader.Core.Providers;

/// <summary>
/// Finds the repository a person means by a link: which platform the server runs, where its address ends and the
/// path of the repository starts. All methods throw <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/>
/// or <see cref="ProviderException"/> with a message for the user.
/// </summary>
/// <param name="known">Servers whose platform the user or an earlier search has told.</param>
internal sealed class RepositoryLocator(Func<string, Task<HttpResponseMessage?>> request, IReadOnlyCollection<ProviderInstance> known)
{
    /// <summary>A server can run below a folder of its host, such as https://example.org/git/owner/name.</summary>
    private const int MaxFolders = 2;

    /// <param name="kind">Null to recognize the platform.</param>
    internal async Task<(RepositoryAddress Address, RepositoryDetails Details)> FindAsync(string link, ProviderKind? kind)
    {
        if (RepositoryAddress.TryParse(link.Trim(), kind ?? ProviderKind.Gitea, out RepositoryAddress? saved))
            return await RequestAsync(saved);
        if (!ProviderInstance.TryNormalize(link.Split('?', '#')[0], out string normalized))
            throw new ArgumentException("Enter the web address of a repository, such as https://gitlab.com/group/project.");

        Uri uri = new(normalized);
        string origin = uri.GetLeftPart(UriPartial.Authority);
        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        // GitLab separates the project from its pages with a dash.
        int page = Array.IndexOf(parts, "-");
        if (page >= 0) parts = parts[..page];
        if (parts.Length < 2) throw new ArgumentException("The address does not contain a repository. Enter it as https://host/owner/repository.");

        if (ProviderInstance.FindWellKnown(origin) is ProviderInstance wellKnown)
        {
            if (kind is not null && kind != wellKnown.Kind) throw new ArgumentException($"{wellKnown.Host} runs {wellKnown.Kind}, not {kind}.");
            return await RequestAsync(Create(wellKnown, parts));
        }
        if (kind == ProviderKind.GitHub) throw new ArgumentException("Only github.com is supported for GitHub, not GitHub Enterprise servers.");

        Exception? firstFailure = null;
        for (int folders = 0; folders <= Math.Min(MaxFolders, parts.Length - 2); folders++)
        {
            string baseUrl = string.Join('/', parts[..folders].Prepend(origin));
            ProviderKind? found = kind ?? await RecognizeAsync(baseUrl);
            if (found is null) continue;
            try
            {
                return await RequestAsync(Create(new ProviderInstance(found.Value, baseUrl), parts[folders..]));
            }
            catch (Exception exception) when (exception is KeyNotFoundException || kind is not null && exception is ProviderException or ArgumentException)
            {
                // The root of the host can answer too, for example because it redirects to the folder.
                firstFailure ??= exception;
            }
        }
        throw firstFailure ?? NotRecognized(origin);
    }

    /// <param name="kind">Without a server, its public one is meant, and without both GitHub.</param>
    internal async Task<(RepositoryAddress Address, RepositoryDetails Details)> FindAsync(string owner, string name, ProviderKind? kind, string? server)
    {
        ProviderInstance instance = string.IsNullOrWhiteSpace(server)
            ? ProviderInstance.WellKnown.First(candidate => candidate.Kind == (kind ?? ProviderKind.GitHub)) : await FindInstanceAsync(server, kind);
        // Only GitLab has groups within groups. TryCreate refuses other paths with more than two parts.
        string path = $"{owner.Trim().Trim('/')}/{name.Trim().Trim('/')}";
        return await RequestAsync(RepositoryAddress.TryCreate(instance, path, out RepositoryAddress? address) ? address
            : throw new ArgumentException($"\"{path}\" is not a valid owner and repository name on {instance.DisplayName}."));
    }

    /// <summary>Finds out what runs at the address of a server, for example to save an access token for it.</summary>
    internal async Task<ProviderInstance> FindInstanceAsync(string address, ProviderKind? kind)
    {
        if (!ProviderInstance.TryNormalize(address, out string baseUrl)) throw new ArgumentException("Enter the web address of the server, such as https://git.example.org.");
        if (ProviderInstance.FindWellKnown(baseUrl) is ProviderInstance wellKnown) return wellKnown;
        if (kind == ProviderKind.GitHub) throw new ArgumentException("Only github.com is supported for GitHub, not GitHub Enterprise servers.");
        return new ProviderInstance(kind ?? await RecognizeAsync(baseUrl) ?? throw NotRecognized(baseUrl), baseUrl);
    }

    private static ArgumentException NotRecognized(string server) => new(
        $"{new Uri(server).Authority} was not recognized as a GitLab, Gitea or Forgejo server. If it is one, choose the platform yourself; a server that requires a login also needs an access token.");

    private static RepositoryAddress Create(ProviderInstance instance, string[] parts)
    {
        // Only GitLab has paths of any depth; elsewhere the rest names a page of the repository.
        string path = string.Join('/', instance.Kind == ProviderKind.GitLab ? parts : parts[..2]);
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        return RepositoryAddress.TryCreate(instance, path, out RepositoryAddress? address) ? address
            : throw new ArgumentException($"\"{path}\" is not a valid repository path.");
    }

    /// <summary>Returns null if the server is none of the supported ones.</summary>
    private async Task<ProviderKind?> RecognizeAsync(string baseUrl)
    {
        if (known.FirstOrDefault(instance => instance.BaseUrl == baseUrl) is ProviderInstance instance) return instance.Kind;
        // Forgejo also answers like Gitea, so it is asked first.
        foreach ((string path, ProviderKind kind) in new[]
                 { ("/api/forgejo/v1/version", ProviderKind.Forgejo), ("/api/v1/version", ProviderKind.Gitea), ("/api/v4/version", ProviderKind.GitLab) })
        {
            using HttpResponseMessage response = await request(baseUrl + path)
                ?? throw new ProviderException($"No response from {new Uri(baseUrl).Authority}. Check the address and your connection.");
            // Without a login GitLab does not tell its version, but it refuses in its own way.
            bool refusedByGitLab = kind == ProviderKind.GitLab && response.StatusCode == HttpStatusCode.Unauthorized;
            if ((response.IsSuccessStatusCode || refusedByGitLab)
                && HasText(await response.Content.ReadAsStringAsync(), refusedByGitLab ? "message" : "version")) return kind;
        }
        return null;
    }

    private static bool HasText(string json, string property)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(property, out JsonElement value)
                && value.ValueKind == JsonValueKind.String;
        }
        catch (JsonException) { return false; }
    }

    private async Task<(RepositoryAddress Address, RepositoryDetails Details)> RequestAsync(RepositoryAddress address)
    {
        ReleaseProvider provider = ReleaseProvider.For(address.Instance);
        using HttpResponseMessage? response = await request(provider.RepositoryUrl(address));
        if (response is { StatusCode: HttpStatusCode.NotFound })
        {
            throw new KeyNotFoundException($"{address.Path} was not found on {address.Instance.DisplayName}."
                + (address.Instance.Kind == ProviderKind.GitHub ? "" : " If it is private, save an access token for this server first."));
        }
        if (response is not { IsSuccessStatusCode: true }) throw new ProviderException(await ProviderError.DescribeAsync(response, address.Instance));

        RepositoryDetails? details;
        try { details = provider.ParseRepository(await response.Content.ReadAsStringAsync()); }
        catch (JsonException) { details = null; }
        if (details is null) throw new ProviderException(ProviderError.InvalidAnswer(address.Instance));
        // The server knows the right spelling. GitHub's address keeps the entered one, as it always has.
        if (address.Instance.Kind != ProviderKind.GitHub && RepositoryAddress.TryCreate(address.Instance, details.Path, out RepositoryAddress? canonical))
            address = canonical;
        return (address, details);
    }
}

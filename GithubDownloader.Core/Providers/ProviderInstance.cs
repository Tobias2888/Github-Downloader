using System.Text.Json.Serialization;

namespace GithubDownloader.Core.Providers;

/// <summary>The software that hosts a repository. Gitea and Forgejo share one API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProviderKind>))]
public enum ProviderKind { GitHub, GitLab, Gitea, Forgejo }

/// <summary>One server, public or self-hosted. Access tokens belong to an instance and are only ever sent to it.</summary>
/// <param name="BaseUrl">Its web address without a trailing slash, such as https://git.example.org or https://example.org/git.</param>
public sealed record ProviderInstance(ProviderKind Kind, string BaseUrl)
{
    private const string GitHubApiHost = "api.github.com";

    public static readonly ProviderInstance GitHub = new(ProviderKind.GitHub, "https://github.com");

    /// <summary>Public servers whose platform is known without asking them.</summary>
    public static readonly IReadOnlyList<ProviderInstance> WellKnown =
    [
        GitHub, new(ProviderKind.GitLab, "https://gitlab.com"), new(ProviderKind.Forgejo, "https://codeberg.org"), new(ProviderKind.Gitea, "https://gitea.com")
    ];

    public string ApiUrl => Kind switch
    {
        ProviderKind.GitHub => "https://" + GitHubApiHost,
        ProviderKind.GitLab => BaseUrl + "/api/v4",
        _ => BaseUrl + "/api/v1"
    };

    /// <summary>The address without https://, as it stands in the names of repositories outside GitHub.</summary>
    public string Host => BaseUrl[(BaseUrl.IndexOf("://", StringComparison.Ordinal) + 3)..];

    public string DisplayName => Kind == ProviderKind.GitHub ? "GitHub" : $"{Kind} ({Host})";

    /// <summary>Names stay unique across servers, because folders and installed apps are named after them.</summary>
    public string NameOf(string path) => Kind == ProviderKind.GitHub ? path : $"{Host}/{path}";

    /// <summary>Whether the address belongs to this server. For GitHub that is its API, which also serves the assets.</summary>
    public bool Contains(Uri? address)
    {
        if (address is not { IsAbsoluteUri: true, UserInfo.Length: 0 }) return false;
        Uri root = new((Kind == ProviderKind.GitHub ? ApiUrl : BaseUrl) + "/");
        return address.Scheme == root.Scheme && address.Port == root.Port
            && address.Host.Equals(root.Host, StringComparison.OrdinalIgnoreCase)
            && address.AbsolutePath.StartsWith(root.AbsolutePath, StringComparison.Ordinal);
    }

    /// <summary>Whether this server's access token may be sent there: only to the server itself, and only encrypted or on this computer.</summary>
    public bool MayReceiveToken(Uri? address) => Contains(address) && (address!.Scheme == Uri.UriSchemeHttps || address.IsLoopback);

    /// <summary>Reads the address of a server as a person would enter it. The scheme may be left out.</summary>
    public static bool TryNormalize(string? text, out string baseUrl)
    {
        baseUrl = "";
        text = text?.Trim() ?? "";
        if (text.Length == 0) return false;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0
            || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        baseUrl = (uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath).TrimEnd('/');
        return true;
    }

    public static ProviderInstance? FindWellKnown(string baseUrl) => baseUrl is "https://www.github.com" or "https://api.github.com" ? GitHub
        : WellKnown.FirstOrDefault(instance => instance.BaseUrl == baseUrl);
}

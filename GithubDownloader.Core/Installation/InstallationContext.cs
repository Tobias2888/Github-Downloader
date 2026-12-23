using GithubDownloader.Core.Enums;

namespace GithubDownloader.Core.Installation;

/// <summary>Authorization settings captured for one operation, never shared between requests.</summary>
public sealed record InstallationContext(Platform Platform, string? RootPassword = null)
{
    /// <summary>For operations that never ask for administrator rights, and for tests.</summary>
    internal static readonly InstallationContext Terminal = new(Platform.Terminal);

    // The generated text would contain the password.
    public override string ToString() => $"{nameof(InstallationContext)} {{ Platform = {Platform} }}";
}

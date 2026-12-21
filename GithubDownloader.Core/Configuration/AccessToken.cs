using SecretsLib;

namespace GithubDownloader.Core.Configuration;

/// <summary>Where the GitHub personal access token is kept.</summary>
public interface IAccessTokenStore
{
    string? Lookup();
    void Store(string token);
    void Clear();
}

/// <summary>The personal access token used for GitHub requests. Desktop apps keep it in the system keyring.</summary>
public static class AccessToken
{
    public static IAccessTokenStore Store { get; set; } = new KeyringAccessTokenStore();

    public static string? Lookup() => Store.Lookup();
}

/// <summary>Keeps the token in the user's keyring (Secret Service, Windows Credential Manager, macOS Keychain).</summary>
public sealed class KeyringAccessTokenStore : IAccessTokenStore
{
    private const string Key = "pat";

    public string? Lookup() => SecretsManager.LookupSecret(Key);

    public void Store(string token) => SecretsManager.StoreSecret(Key, token);

    public void Clear() => SecretsManager.ClearSecret(Key);
}

/// <summary>
/// Keeps the token in a file only its owner can read. For services without a desktop session, where no keyring
/// is unlocked (or installed).
/// </summary>
public sealed class FileAccessTokenStore(string path) : IAccessTokenStore
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public string Path { get; } = path;

    public string? Lookup()
    {
        if (!File.Exists(Path)) return null;
        string token = File.ReadAllText(Path).Trim();
        return token.Length == 0 ? null : token;
    }

    public void Store(string token) => AtomicFile.WriteAllText(Path, token, OperatingSystem.IsWindows() ? null : OwnerOnly);

    public void Clear() => File.Delete(Path);
}

using LoggerLib;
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
/// The keyring for a background service: never asks the user to unlock it by itself. While it is locked, requests
/// go out without a token, and the next lookup tries again.
/// </summary>
public sealed class BackgroundKeyringAccessTokenStore : IAccessTokenStore
{
    private const string Key = "pat";
    private static volatile bool _isLocked;

    /// <summary>True if the last lookup found a token that a locked keyring holds.</summary>
    public static bool IsLocked => _isLocked;

    public static event Action? LockedChanged;

    public string? Lookup()
    {
        string? token;
        bool locked;
        try
        {
            token = SecretsManager.LookupSecretWithoutPrompt(Key, out locked);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // No keyring service, as on a machine without a desktop. Public repositories work without a token.
            _ = Logger.LogW($"The keyring is not available ({exception.GetType().Name})");
            return null;
        }
        if (_isLocked != locked)
        {
            _isLocked = locked;
            _ = Logger.LogW(locked ? "The keyring is locked; GitHub requests are sent without the access token" : "The keyring is unlocked again");
            LockedChanged?.Invoke();
        }
        return token;
    }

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

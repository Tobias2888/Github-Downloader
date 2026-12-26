using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GithubDownloader.Core.Providers;
using LoggerLib;
using SecretsLib;

namespace GithubDownloader.Core.Configuration;

/// <summary>Where the access tokens are kept, one for each server.</summary>
public interface IAccessTokenStore
{
    string? Lookup(ProviderInstance server);
    void Store(ProviderInstance server, string token);
    void Clear(ProviderInstance server);
}

/// <summary>The access tokens for GitHub and other servers. Desktop apps keep them in the system keyring.</summary>
public static class AccessToken
{
    private sealed record SavedServer(ProviderKind Kind, string BaseUrl);

    private static readonly Lock ServersLock = new();

    public static IAccessTokenStore Store { get; set; } = new KeyringAccessTokenStore();

    /// <summary>Keyrings cannot be searched, so the servers with a token are listed here. The tokens are not.</summary>
    private static string ServersFilePath => Path.Join(FileManager.AppdataPath, "token-servers.json");

    /// <summary>The servers other than GitHub for which a token was saved.</summary>
    public static IReadOnlyList<ProviderInstance> Servers
    {
        get
        {
            lock (ServersLock)
            {
                try
                {
                    if (!File.Exists(ServersFilePath)) return [];
                    return (JsonSerializer.Deserialize<List<SavedServer>>(File.ReadAllText(ServersFilePath)) ?? [])
                        .Select(server => new ProviderInstance(server.Kind, server.BaseUrl)).ToList();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
                {
                    _ = Logger.LogE($"The list of servers with an access token could not be read ({exception.GetType().Name})");
                    return [];
                }
            }
        }
    }

    public static string? Lookup(ProviderInstance server) => Store.Lookup(server);

    /// <summary>The token for a request, or null if none was saved for the server it goes to.</summary>
    internal static Credential? For(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? address)) return null;
        // A server can run in a folder of another one, so the closest address counts.
        ProviderInstance? server = Servers.Prepend(ProviderInstance.GitHub).Where(server => server.MayReceiveToken(address)).MaxBy(server => server.BaseUrl.Length);
        return server is not null && Lookup(server) is { Length: > 0 } token ? new Credential(server, token) : null;
    }

    /// <exception cref="ArgumentException">The connection to the server is not encrypted.</exception>
    public static void Save(ProviderInstance server, string token)
    {
        if (!server.MayReceiveToken(new Uri(server.ApiUrl + "/")))
            throw new ArgumentException("An access token can only be used with an https:// address, because it would be readable on the network otherwise.");
        Store.Store(server, token);
        if (server.Kind != ProviderKind.GitHub) ChangeServers(servers => servers.Where(saved => saved.BaseUrl != server.BaseUrl).Append(server));
    }

    public static void Remove(ProviderInstance server)
    {
        Store.Clear(server);
        if (server.Kind != ProviderKind.GitHub) ChangeServers(servers => servers.Where(saved => saved.BaseUrl != server.BaseUrl));
    }

    /// <summary>Asks the user to unlock the keyring if one of the tokens needs it.</summary>
    public static void UnlockKeyring()
    {
        KeyringAccessTokenStore keyring = new();
        foreach (ProviderInstance server in Servers.Prepend(ProviderInstance.GitHub)) _ = keyring.Lookup(server);
    }

    private static void ChangeServers(Func<IReadOnlyList<ProviderInstance>, IEnumerable<ProviderInstance>> change)
    {
        lock (ServersLock)
            AtomicFile.WriteAllText(ServersFilePath, JsonSerializer.Serialize(change(Servers).Select(server => new SavedServer(server.Kind, server.BaseUrl))));
    }

    /// <summary>GitHub's key is the one that all versions of the app have used.</summary>
    internal static string KeyOf(ProviderInstance server) => server.Kind == ProviderKind.GitHub ? "pat" : "pat:" + server.BaseUrl;
}

/// <summary>Keeps the tokens in the user's keyring (Secret Service, Windows Credential Manager, macOS Keychain).</summary>
public sealed class KeyringAccessTokenStore : IAccessTokenStore
{
    public string? Lookup(ProviderInstance server) => SecretsManager.LookupSecret(AccessToken.KeyOf(server));

    public void Store(ProviderInstance server, string token) => SecretsManager.StoreSecret(AccessToken.KeyOf(server), token);

    public void Clear(ProviderInstance server) => SecretsManager.ClearSecret(AccessToken.KeyOf(server));
}

/// <summary>
/// The keyring for a background service: never asks the user to unlock it by itself. While it is locked, requests
/// go out without a token, and the next lookup tries again.
/// </summary>
public sealed class BackgroundKeyringAccessTokenStore : IAccessTokenStore
{
    private static readonly HashSet<string> LockedKeys = [];

    /// <summary>True if the last lookup of any token found that a locked keyring holds it.</summary>
    public static bool IsLocked { get { lock (LockedKeys) return LockedKeys.Count > 0; } }

    public static event Action? LockedChanged;

    public string? Lookup(ProviderInstance server)
    {
        string key = AccessToken.KeyOf(server);
        string? token;
        bool locked;
        try
        {
            token = SecretsManager.LookupSecretWithoutPrompt(key, out locked);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // No keyring service, as on a machine without a desktop. Public repositories work without a token.
            _ = Logger.LogW($"The keyring is not available ({exception.GetType().Name})");
            return null;
        }
        SetLocked(key, locked);
        return token;
    }

    private static void SetLocked(string key, bool locked)
    {
        bool isLocked;
        lock (LockedKeys)
        {
            bool wasLocked = LockedKeys.Count > 0;
            if (locked) LockedKeys.Add(key);
            else LockedKeys.Remove(key);
            isLocked = LockedKeys.Count > 0;
            if (isLocked == wasLocked) return;
        }
        _ = Logger.LogW(isLocked ? "The keyring is locked; requests are sent without the access tokens" : "The keyring is unlocked again");
        LockedChanged?.Invoke();
    }

    public void Store(ProviderInstance server, string token) => SecretsManager.StoreSecret(AccessToken.KeyOf(server), token);

    public void Clear(ProviderInstance server)
    {
        SecretsManager.ClearSecret(AccessToken.KeyOf(server));
        SetLocked(AccessToken.KeyOf(server), false);
    }
}

/// <summary>
/// Keeps the tokens in files only their owner can read. For services without a desktop session, where no keyring
/// is unlocked (or installed).
/// </summary>
/// <param name="path">The file for GitHub's token; those for other servers are stored beside it.</param>
public sealed class FileAccessTokenStore(string path) : IAccessTokenStore
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public string PathOf(ProviderInstance server)
    {
        if (server.Kind == ProviderKind.GitHub) return path;
        // The hash keeps servers apart whose addresses only differ in replaced characters.
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server.BaseUrl))).ToLowerInvariant()[..12];
        return Path.Join(Path.GetDirectoryName(path), $"token-{Regex.Replace(server.Host, "[^A-Za-z0-9.-]", "_")}-{hash}");
    }

    public string? Lookup(ProviderInstance server)
    {
        string file = PathOf(server);
        if (!File.Exists(file)) return null;
        string token = File.ReadAllText(file).Trim();
        return token.Length == 0 ? null : token;
    }

    public void Store(ProviderInstance server, string token) => AtomicFile.WriteAllText(PathOf(server), token, OperatingSystem.IsWindows() ? null : OwnerOnly);

    public void Clear(ProviderInstance server) => File.Delete(PathOf(server));
}

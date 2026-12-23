using System.Security.Cryptography;
using System.Text;
using GithubDownloader.Core.Configuration;

namespace GithubDownloader.Core.Daemon;

/// <summary>Where the daemon listens for the apps on this computer.</summary>
public static class DaemonEndpoint
{
    /// <summary>The interface a request comes from: desktop or cli.</summary>
    public const string ClientHeader = "X-Ghd-Client";

    /// <summary>A random ID of one running client. Whoever knows it can answer questions of the jobs that client started.</summary>
    public const string ClientIdHeader = "X-Ghd-Client-Id";

    /// <summary>The socket of the system service in server mode; only root can open it.</summary>
    public const string ServerSocketPath = "/run/github-downloader/daemon.sock";

    /// <summary>The longest socket path that works on every system (macOS allows 104 bytes including the end).</summary>
    private const int MaxSocketPathBytes = 103;

    /// <summary>
    /// The socket of this user's daemon. It has a folder of its own, which only the user can enter, so nobody else
    /// can connect even before the socket's own permissions are set.
    /// </summary>
    public static string UserSocketPath
    {
        get
        {
            string? runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            // A separate data folder means a separate daemon.
            bool useRuntimeDirectory = OperatingSystem.IsLinux() && !FileManager.HasCustomDataPath
                && !string.IsNullOrEmpty(runtimeDirectory) && Path.IsPathFullyQualified(runtimeDirectory);
            string path = useRuntimeDirectory
                ? Path.Join(runtimeDirectory, "github-downloader", "daemon.sock")
                : Path.Join(FileManager.AppdataPath, "run", "daemon.sock");
            if (Encoding.UTF8.GetByteCount(path) > MaxSocketPathBytes)
                throw new InvalidOperationException($"The path of the daemon's socket is too long: {path}");
            return path;
        }
    }

    /// <summary>The Windows pipe of this user's daemon; the pipe itself only accepts the same user.</summary>
    public static string PipeName =>
        "github-downloader-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FileManager.AppdataPath.ToUpperInvariant())))[..16];
}

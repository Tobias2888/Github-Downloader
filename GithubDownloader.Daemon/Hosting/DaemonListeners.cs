using System.Net.Sockets;
using GithubDownloader.Core.Daemon;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace GithubDownloader.Daemon.Hosting;

/// <summary>Opens the socket or pipe for the apps on this computer.</summary>
public static class DaemonListeners
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static string? SocketPath(DaemonOptions options) => OperatingSystem.IsWindows() ? null
        : options.ServerMode ? DaemonEndpoint.ServerSocketPath : DaemonEndpoint.UserSocketPath;

    /// <summary>Call while holding the instance lock: a socket that is still there was left by a crash.</summary>
    public static void Prepare(string? socketPath)
    {
        if (socketPath is null || OperatingSystem.IsWindows()) return;
        string directory = Path.GetDirectoryName(socketPath)!;
        Directory.CreateDirectory(directory, OwnerOnly | UnixFileMode.UserExecute);
        // It may already exist with other permissions.
        File.SetUnixFileMode(directory, OwnerOnly | UnixFileMode.UserExecute);
        File.Delete(socketPath);
    }

    public static void Listen(KestrelServerOptions server, string? socketPath)
    {
        if (socketPath is null) server.ListenNamedPipe(DaemonEndpoint.PipeName, ConnectionTrust.MarkAsLocal);
        else server.ListenUnixSocket(socketPath, ConnectionTrust.MarkAsLocal);
    }

    public static void Protect(string? socketPath)
    {
        if (socketPath is not null && !OperatingSystem.IsWindows()) File.SetUnixFileMode(socketPath, OwnerOnly);
    }
}

using System.Net;

namespace GithubDownloader.Client;

/// <summary>The daemon cannot be reached or started; the message tells the user what to do.</summary>
public class DaemonUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>This computer runs GitHub Downloader as a server, which only root may control from here.</summary>
public sealed class ServerModeException() : DaemonUnavailableException(
    "GitHub Downloader runs in server mode on this computer. Use its web UI, or run the command with sudo. " +
    "To go back to normal use, run: sudo ghd daemon mode user");

/// <summary>The daemon refused a request; the message is meant for the user.</summary>
public sealed class DaemonRequestException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

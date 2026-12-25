using System.Diagnostics;
using Avalonia;
using GithubDownloader.Client;
using GithubDownloader.Desktop;
using GithubDownloader.Desktop.Services;

namespace GithubDownloader.Tests;

/// <summary>Connects the desktop app of a UI test to a real daemon. Use on the UI thread.</summary>
internal static class DesktopConnection
{
    public static async Task<DaemonSession> ConnectDesktopAsync(this DaemonProcess daemon)
    {
        DaemonSession session = ((App)Application.Current!).Session;
        session.Connect(new DaemonClient("desktop", daemon.Socket));
        await session.Ready.WaitAsync(DaemonProcess.Limit);
        if (session.Problem is not null) throw new InvalidOperationException(session.Problem);
        return session;
    }

    public static async Task UntilAsync(Func<bool> condition, string expected)
    {
        Stopwatch time = Stopwatch.StartNew();
        while (!condition())
        {
            if (time.Elapsed > DaemonProcess.Limit) throw new TimeoutException($"This did not happen: {expected}");
            await Task.Delay(10);
        }
    }
}

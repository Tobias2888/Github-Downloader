using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Desktop.Services;

internal static class RepoAppRuntime
{
    private static readonly Dictionary<string, RepoAppLogSession> Sessions = [];

    private static readonly Dictionary<string, bool> LastCanOpen = [];
    // Every lookup may start the package manager.
    private static readonly SemaphoreSlim Lookups = new(2);

    /// <summary>What the last lookup said, so that a new page does not have to wait for its own. For the UI thread.</summary>
    internal static bool CouldOpen(Repo repo) => LastCanOpen.GetValueOrDefault(repo.Id);

    /// <summary>Looks for the app's launcher without holding up the UI. For the UI thread.</summary>
    internal static async Task<bool> CanOpenAsync(Repo repo)
    {
        await Lookups.WaitAsync();
        try { return LastCanOpen[repo.Id] = await Task.Run(() => RepoDesktopEntry.Resolve(repo) is not null); }
        finally { Lookups.Release(); }
    }

    internal static RepoAppLogSession? GetSession(Repo repo) => Sessions.GetValueOrDefault(repo.Id);

    internal static bool TryOpen(Repo repo, out RepoAppLogSession? session, out string error)
    {
        session = null;
        error = "";
        if (!OperatingSystem.IsLinux())
        {
            error = "Opening installed applications with captured logs is available on Linux.";
            return false;
        }
        RepoDesktopEntry? entry = RepoDesktopEntry.Resolve(repo);
        if (entry is null)
        {
            error = "Could not find one supported application-menu entry for this repository.";
            return false;
        }

        ProcessStartInfo start = new(entry.Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (entry.WorkingDirectory is not null) start.WorkingDirectory = entry.WorkingDirectory;
        foreach (string argument in entry.Arguments) start.ArgumentList.Add(argument);

        try
        {
            Process process = new() { StartInfo = start };
            if (!process.Start())
            {
                process.Dispose();
                error = "The application could not be started.";
                return false;
            }
            session = new RepoAppLogSession(repo.Name);
            Sessions[repo.Id] = session;
            _ = session.CaptureAsync(process);
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception
                                           or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = $"Could not start {repo.Name}: {exception.Message}";
            return false;
        }
    }
}

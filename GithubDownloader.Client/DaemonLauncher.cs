using System.ComponentModel;
using System.Diagnostics;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using LoggerLib;

namespace GithubDownloader.Client;

/// <summary>Finds the running daemon, or starts it the way this computer is set up for.</summary>
public static class DaemonLauncher
{
    /// <summary>Names another daemon program, for development.</summary>
    private const string ProgramVariable = "GITHUB_DOWNLOADER_DAEMON";
    private const int AlreadyRunning = 3;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly string[] UserUnitFolders =
        ["/etc/systemd/user", "/usr/local/lib/systemd/user", "/usr/lib/systemd/user", "/lib/systemd/user"];
    private static int _restartedOutdated;

    /// <summary>Where to look if the daemon does not start.</summary>
    public static string LogDirectory => Path.Join(FileManager.AppdataPath, "logs", "daemon");

    /// <summary>Returns once the daemon answers.</summary>
    /// <exception cref="ServerModeException">Only root may use this computer's daemon.</exception>
    /// <exception cref="DaemonUnavailableException">It could not be started; the message says why.</exception>
    public static async Task<DaemonStatusResponse> EnsureRunningAsync(DaemonClient client, CancellationToken cancellation = default)
    {
        ThrowIfServerModeForbidsAccess();
        DaemonStatusResponse status = await TryConnectAsync(client, cancellation) ?? await StartAsync(client, cancellation);
        if (!IsOlder(status.Version, AppInfo.Version) || Interlocked.Exchange(ref _restartedOutdated, 1) != 0) return status;

        // After an update the old daemon goes on running until no job needs it.
        _ = Logger.LogI($"Asking the daemon {status.Version} to restart as {AppInfo.Version}");
        try
        {
            await client.RestartDaemonAsync(cancellation);
            if ((await client.GetJobsAsync(cancellation)).Any(job => job.State is JobStates.Queued or JobStates.Running)) return status;
            Stopwatch time = Stopwatch.StartNew();
            while (time.Elapsed < TimeSpan.FromSeconds(5) && (await client.GetStatusAsync(cancellation)).ProcessId == status.ProcessId)
                await Task.Delay(100, cancellation);
        }
        catch (DaemonUnavailableException) { /* It has stopped. */ }
        return await TryConnectAsync(client, cancellation) ?? await StartAsync(client, cancellation);
    }

    /// <summary>Returns null if no daemon is running.</summary>
    public static async Task<DaemonStatusResponse?> TryConnectAsync(DaemonClient client, CancellationToken cancellation = default)
    {
        if (client.IsSocketMissing) return null;
        try { return await client.GetStatusAsync(cancellation); }
        catch (DaemonUnavailableException) { return null; }
    }

    public static void ThrowIfServerModeForbidsAccess()
    {
        if (ServerMode.IsEnabled && !Environment.IsPrivilegedProcess) throw new ServerModeException();
    }

    internal static bool IsOlder(string version, string than) =>
        Version.TryParse(version.Split('-', '+')[0], out Version? left) && Version.TryParse(than.Split('-', '+')[0], out Version? right) && left < right;

    private static async Task<DaemonStatusResponse> StartAsync(DaemonClient client, CancellationToken cancellation)
    {
        string where = $"See the newest log in {LogDirectory}.";
        Process? process = null;
        try
        {
            if (ServerMode.IsEnabled)
            {
                where = $"See: sudo journalctl -u {ServerMode.ServerUnit}";
                await StartUnitAsync(["start", ServerMode.ServerUnit], cancellation);
            }
            else if (HasUserUnit() && await StartUnitAsync(["--user", "start", ServerMode.UserUnit], cancellation))
                where = $"See: journalctl --user -u {ServerMode.UserUnit}";
            else process = StartProcess();

            Stopwatch time = Stopwatch.StartNew();
            while (time.Elapsed < StartTimeout)
            {
                if (await TryConnectAsync(client, cancellation) is DaemonStatusResponse status) return status;
                if (process is { HasExited: true })
                {
                    if (process.ExitCode != AlreadyRunning)
                        throw new DaemonUnavailableException($"GitHub Downloader's background service could not start: {await ReadErrorAsync(process)} {where}");
                    // Another client was faster, or an older daemon is still finishing its work.
                    process.Dispose();
                    await Task.Delay(500, cancellation);
                    if (await TryConnectAsync(client, cancellation) is DaemonStatusResponse other) return other;
                    process = StartProcess();
                }
                await Task.Delay(50, cancellation);
            }
            throw new DaemonUnavailableException($"GitHub Downloader's background service does not answer. {where}");
        }
        finally { process?.Dispose(); }
    }

    // The unit is not for root: a daemon started by each of root's logins would keep the server from using the same data.
    private static bool HasUserUnit() => OperatingSystem.IsLinux() && !FileManager.HasCustomDataPath && !Environment.IsPrivilegedProcess
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"))
        && UserUnitFolders.Any(folder => File.Exists(Path.Join(folder, ServerMode.UserUnit)));

    private static async Task<bool> StartUnitAsync(string[] arguments, CancellationToken cancellation)
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo("systemctl", arguments)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            })!;
            Task<string> error = process.StandardError.ReadToEndAsync(cancellation);
            await process.WaitForExitAsync(cancellation).WaitAsync(StartTimeout, cancellation);
            if (process.ExitCode == 0) return true;
            _ = Logger.LogW($"systemctl {string.Join(' ', arguments)} failed: {(await error).Trim()}");
        }
        catch (Exception exception) when (exception is Win32Exception or TimeoutException)
        {
            _ = Logger.LogW($"systemctl could not be used: {exception.Message}");
        }
        return false;
    }

    private static Process StartProcess()
    {
        string program = FindProgram() ?? throw new DaemonUnavailableException(
            "GitHub Downloader's background service (ghd-daemon) was not found. Install GitHub Downloader again.");
        ProcessStartInfo start = OperatingSystem.IsWindows()
            // Started through the shell so that it does not inherit, and keep open, this program's output.
            ? new ProcessStartInfo(program) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden }
            : new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("--exit-when-idle");
        // Not the current folder, which may be on a drive the user wants to remove.
        start.WorkingDirectory = Path.GetDirectoryName(program)!;
        _ = Logger.LogI("Starting the daemon");
        try { return Process.Start(start) ?? throw new DaemonUnavailableException("GitHub Downloader's background service could not be started."); }
        catch (Win32Exception exception)
        {
            throw new DaemonUnavailableException($"GitHub Downloader's background service could not be started: {exception.Message}", exception);
        }
    }

    private static async Task<string> ReadErrorAsync(Process process)
    {
        if (OperatingSystem.IsWindows()) return $"error {process.ExitCode}.";
        string error = await process.StandardError.ReadToEndAsync();
        return error.Trim().Split('\n')[0] is { Length: > 0 } line ? line : $"error {process.ExitCode}.";
    }

    private static string? FindProgram()
    {
        string name = OperatingSystem.IsWindows() ? "ghd-daemon.exe" : "ghd-daemon";
        string? configured = Environment.GetEnvironmentVariable(ProgramVariable);
        if (!string.IsNullOrEmpty(configured)) return File.Exists(configured) ? Path.GetFullPath(configured) : null;

        string bundled = Path.Join(AppContext.BaseDirectory, "daemon");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPIMAGE")) && File.Exists(Path.Join(bundled, name)))
            return Path.Join(CopyOutOfAppImage(bundled, Path.Join(FileManager.AppdataPath, "daemon"), AppInfo.Version), name);
        string[] candidates = [Path.Join(AppContext.BaseDirectory, name), Path.Join(bundled, name), Path.Join("/opt", "Github-Downloader", name)];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// The files of an AppImage disappear when the app closes, but the daemon goes on, so it runs from a copy.
    /// Returns the folder of the copy.
    /// </summary>
    internal static string CopyOutOfAppImage(string source, string target, string version)
    {
        string copy = Path.Join(target, version);
        if (Directory.Exists(copy)) return copy;
        Directory.CreateDirectory(target);
        string partial = Path.Join(target, ".new-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Join(partial, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
            // Renamed as a whole, so an interrupted copy is never used.
            Directory.Move(partial, copy);
        }
        catch (IOException) when (Directory.Exists(copy)) { /* Another client was faster. */ }
        finally
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        }
        foreach (string old in Directory.GetDirectories(target).Where(folder => folder != copy && !Path.GetFileName(folder).StartsWith('.')))
        {
            try { Directory.Delete(old, recursive: true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _ = Logger.LogW($"An old copy of the daemon could not be deleted ({exception.GetType().Name})");
            }
        }
        return copy;
    }
}

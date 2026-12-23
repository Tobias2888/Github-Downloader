using System.ComponentModel;
using System.Diagnostics;
using GithubDownloader.Cli.Args;
using GithubDownloader.Client;
using GithubDownloader.Core;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Daemon;
using LoggerLib;

namespace GithubDownloader.Cli;

/// <summary>
/// Switches the computer between a daemon for each user and one server for all. This only enables one systemd unit
/// and disables the other; each mode keeps its own data.
/// </summary>
internal sealed class ModeSwitch(TextWriter output, TextWriter error)
{
    // Replaceable for tests, which must not change the computer.
    internal Func<string[], Task<int>> Systemctl { get; init; } = RunSystemctlAsync;
    internal bool IsRoot { get; init; } = Environment.IsPrivilegedProcess;
    internal bool HasSystemd { get; init; } = OperatingSystem.IsLinux() && Directory.Exists("/run/systemd/system");
    internal string ServerSocket { get; init; } = DaemonEndpoint.ServerSocketPath;
    internal Func<IEnumerable<string>> UserSockets { get; init; } = FindUserSockets;
    internal string[] UnitFolders { get; init; } = ["/etc/systemd/system", "/usr/lib/systemd/system", "/lib/systemd/system"];

    internal async Task<int> RunAsync(bool server)
    {
        string mode = server ? "server" : "user";
        if (!HasSystemd || !UnitFolders.Any(folder => File.Exists(Path.Join(folder, ServerMode.ServerUnit))))
        {
            error.WriteLine("The mode can only be changed on Linux with systemd and the github-downloader or github-downloader-headless package.");
            return CliArgs.Failure;
        }
        if (!IsRoot)
        {
            error.WriteLine($"This changes the mode for the whole computer. Run: sudo {AppInfo.CliName} daemon mode {mode}");
            return CliArgs.Failure;
        }
        _ = Logger.LogI($"CLI action: daemon mode {mode}");
        return server ? await EnableServerAsync() : await DisableServerAsync();
    }

    private async Task<int> EnableServerAsync()
    {
        List<string> running = UserSockets().ToList();
        foreach (string socket in running)
            if (await IsBusyAsync(socket)) return ReportBusy();

        // Enabled first: from now on the users' apps no longer start their own daemons.
        if (await Systemctl(["enable", ServerMode.ServerUnit]) != 0 || await Systemctl(["--global", "disable", ServerMode.UserUnit]) != 0)
            return await RevertAsync();
        // Root's own daemon uses the same data as the server.
        foreach (string socket in running) await StopAsync(socket);
        if (await Systemctl(["start", ServerMode.ServerUnit]) != 0) return await RevertAsync();

        using DaemonClient client = new("cli", ServerSocket);
        WebAccessResponse web;
        try
        {
            await WaitUntilReadyAsync(client);
            web = await client.UpdateWebAsync(new UpdateWebAccessRequest(Enabled: true, Access: "network"));
        }
        catch (DaemonRequestException exception)
        {
            output.WriteLine("Server mode is on.");
            error.WriteLine($"The web UI could not be turned on: {exception.Message} Choose another port with: sudo {AppInfo.CliName} daemon port (port), then: sudo {AppInfo.CliName} daemon web on");
            return CliArgs.Failure;
        }
        catch (DaemonUnavailableException)
        {
            error.WriteLine($"Server mode is on, but the server does not answer. See: sudo journalctl -u {ServerMode.ServerUnit}");
            return CliArgs.Failure;
        }
        output.WriteLine("Server mode is on.");
        output.WriteLine(ArgDaemon.DescribeWeb(web));
        output.WriteLine($"Log in as a user in the sudo, wheel or admin group. Turn the web UI off with: sudo {AppInfo.CliName} daemon web off");
        output.WriteLine(ArgDaemon.NetworkWarning);
        output.WriteLine("The server has its own repository list. To take over yours, export it in user mode and import it here.");
        return CliArgs.Success;
    }

    private async Task<int> DisableServerAsync()
    {
        if (await IsBusyAsync(ServerSocket)) return ReportBusy();
        if (await Systemctl(["disable", "--now", ServerMode.ServerUnit]) != 0 || await Systemctl(["--global", "enable", ServerMode.UserUnit]) != 0)
        {
            error.WriteLine("The mode could not be changed. The messages above say why.");
            return CliArgs.Failure;
        }
        output.WriteLine("User mode is on. Each user's service starts at their next login, or as soon as they open the app or use ghd.");
        output.WriteLine("The server's repository list is kept, but each user has their own.");
        return CliArgs.Success;
    }

    private async Task<int> RevertAsync()
    {
        await Systemctl(["disable", "--now", ServerMode.ServerUnit]);
        await Systemctl(["--global", "enable", ServerMode.UserUnit]);
        error.WriteLine("Server mode could not be turned on, so user mode stays. The messages above say why.");
        return CliArgs.Failure;
    }

    private int ReportBusy()
    {
        error.WriteLine("An operation is running. Wait for it to finish, then try again.");
        return CliArgs.Failure;
    }

    private static async Task<bool> IsBusyAsync(string socket)
    {
        using DaemonClient client = new("cli", socket);
        try { return (await client.GetJobsAsync()).Any(job => job.State is JobStates.Queued or JobStates.Running); }
        catch (DaemonUnavailableException) { return false; }
    }

    private static async Task StopAsync(string socket)
    {
        using DaemonClient client = new("cli", socket);
        try
        {
            await client.StopDaemonAsync();
            Stopwatch time = Stopwatch.StartNew();
            while (time.Elapsed < TimeSpan.FromSeconds(10) && await DaemonLauncher.TryConnectAsync(client) is not null) await Task.Delay(100);
            // The connection closes a moment before the data folder is released.
            await Task.Delay(500);
        }
        catch (DaemonUnavailableException) { /* Already gone. */ }
    }

    private static async Task WaitUntilReadyAsync(DaemonClient client)
    {
        Stopwatch time = Stopwatch.StartNew();
        while (await DaemonLauncher.TryConnectAsync(client) is null)
        {
            if (time.Elapsed > TimeSpan.FromSeconds(20)) throw new DaemonUnavailableException("The server does not answer.");
            await Task.Delay(100);
        }
    }

    private static IEnumerable<string> FindUserSockets()
    {
        IEnumerable<string> sockets = Directory.Exists("/run/user")
            ? Directory.GetDirectories("/run/user").Select(folder => Path.Join(folder, "github-downloader", "daemon.sock")) : [];
        return sockets.Append(DaemonEndpoint.UserSocketPath).Distinct().Where(File.Exists);
    }

    private static async Task<int> RunSystemctlAsync(string[] arguments)
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo("systemctl", arguments) { UseShellExecute = false })!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Win32Exception exception)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            return -1;
        }
    }
}

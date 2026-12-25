using System.Globalization;
using GithubDownloader.Client;
using GithubDownloader.Core;
using GithubDownloader.Core.Contracts;

namespace GithubDownloader.Cli.Args;

/// <summary>Shows and changes the background service itself.</summary>
internal static class ArgDaemon
{
    internal const string Usage = "daemon status | web on|off | port (port) | access local|network | mode [user|server] | logs [--follow] [--job id] [--level info|warning|error] [--lines count] | stop";
    internal const string NetworkWarning =
        "Warning: the web UI can now be opened from other computers. It uses plain HTTP, so passwords are sent unencrypted. " +
        "Put it behind a reverse proxy with HTTPS if others can read your network traffic.";

    /// <param name="connect">Returns the client; starts the daemon first if it is not running.</param>
    internal static async Task<int> ExecuteAsync(string[] args, DaemonClient client, Func<Task<DaemonClient>> connect, TextWriter output, TextWriter error)
    {
        switch (args.Length > 1 ? args[1] : "")
        {
            case "status" when args.Length == 2:
                return await ShowStatusAsync(client, output);

            case "web" when args.Length == 3 && args[2] is "on" or "off":
                return await ChangeWebAsync(await connect(), new UpdateWebAccessRequest(Enabled: args[2] == "on"), output);

            case "access" when args.Length == 3 && args[2] is "local" or "network":
                return await ChangeWebAsync(await connect(), new UpdateWebAccessRequest(Access: args[2]), output);

            case "port" when args.Length == 3:
                if (!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
                {
                    error.WriteLine("Choose a port from 1 to 65535.");
                    return CliArgs.Usage;
                }
                return await ChangeWebAsync(await connect(), new UpdateWebAccessRequest(Port: port), output);

            case "mode" when args.Length == 2:
                output.WriteLine(ServerMode.IsEnabled ? "server" : "user");
                return CliArgs.Success;

            case "mode" when args.Length == 3 && args[2] is "user" or "server":
                return await new ModeSwitch(output, error).RunAsync(server: args[2] == "server");

            case "logs":
                return await ShowLogsAsync(args, client, output, error);

            case "stop" when args.Length == 2:
                if (await DaemonLauncher.TryConnectAsync(client) is null)
                {
                    output.WriteLine("Not running.");
                    return CliArgs.Success;
                }
                await client.StopDaemonAsync();
                output.WriteLine("Stopping. A package that is being installed is finished first.");
                return CliArgs.Success;

            default:
                return CliArgs.MissingArgument(Usage, error);
        }
    }

    private static async Task<int> ShowStatusAsync(DaemonClient client, TextWriter output)
    {
        DaemonStatusResponse? status = await DaemonLauncher.TryConnectAsync(client);
        if (status is null)
        {
            output.WriteLine($"Not running ({(ServerMode.IsEnabled ? "server" : "user")} mode). It starts when it is needed.");
            return CliArgs.Success;
        }

        output.WriteLine($"Running: version {status.Version}, {status.Mode} mode, since {status.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} (process {status.ProcessId})");
        output.WriteLine(DescribeWeb(status.Web));
        if (status.KeyringLocked) output.WriteLine("The keyring is locked, so the personal access token is not used.");
        foreach (JobResponse job in (await client.GetJobsAsync()).Where(job => job.State is JobStates.Queued or JobStates.Running))
            output.WriteLine($"Job {job.Id} ({job.Origin}): {job.Title}, {(job.WaitingForInput ? "waiting for input" : job.State)}");
        return CliArgs.Success;
    }

    internal static string DescribeWeb(WebAccessResponse web)
    {
        if (!web.Available) return $"Web UI: not available. {web.Reason}";
        string access = web.Access == "network" ? "network" : "this computer only";
        if (!web.Enabled) return $"Web UI: off (port {web.Port}, {access})";
        return web.Error is null ? $"Web UI: on, {string.Join(", ", web.Addresses)} ({access})" : $"Web UI: on, but not reachable. {web.Error}";
    }

    private static async Task<int> ChangeWebAsync(DaemonClient client, UpdateWebAccessRequest request, TextWriter output)
    {
        WebAccessResponse web = await client.UpdateWebAsync(request);
        output.WriteLine(DescribeWeb(web));
        if (web is { Enabled: true, Access: "network" } && request.Port is null) output.WriteLine(NetworkWarning);
        return CliArgs.Success;
    }

    private static async Task<int> ShowLogsAsync(string[] args, DaemonClient client, TextWriter output, TextWriter error)
    {
        bool follow = false;
        string? job = null;
        string? level = null;
        int lines = 200;
        for (int index = 2; index < args.Length; index++)
        {
            string? value = index + 1 < args.Length ? args[index + 1] : null;
            bool valid = args[index] switch
            {
                "--follow" or "-f" => follow = true,
                "--job" => (job = value) is not null,
                "--level" => (level = value) is "info" or "warning" or "error",
                "--lines" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out lines) && lines > 0,
                _ => false
            };
            if (!valid) return CliArgs.MissingArgument(Usage, error);
            if (args[index] is not ("--follow" or "-f")) index++;
        }

        if (await DaemonLauncher.TryConnectAsync(client) is null)
        {
            error.WriteLine($"GitHub Downloader's background service is not running. Its logs are in {DaemonLauncher.LogDirectory}");
            return CliArgs.Failure;
        }
        if (!follow)
        {
            foreach (LogEntryResponse entry in await client.GetLogsAsync(job, level, lines)) output.WriteLine(Format(entry));
            return CliArgs.Success;
        }
        await foreach (ServerEvent item in client.FollowLogsAsync(job, level, lines, CancellationToken.None))
            output.WriteLine(Format(item.Read<LogEntryResponse>()));
        return CliArgs.Success;
    }

    private static string Format(LogEntryResponse entry) =>
        $"{entry.Time:yyyy-MM-dd HH:mm:ss} [{entry.Level}] {(entry.JobId is null ? "" : $"[job {entry.JobId}] ")}{entry.Text}";
}

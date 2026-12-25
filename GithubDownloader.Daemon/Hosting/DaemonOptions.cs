namespace GithubDownloader.Daemon.Hosting;

/// <param name="ServerMode">Runs as the root system service of a server instead of as the user's daemon.</param>
/// <param name="ExitWhenIdleAfter">Set when a client started the daemon because there is no service manager that does.</param>
public sealed record DaemonOptions(bool ServerMode = false, TimeSpan? ExitWhenIdleAfter = null)
{
    private static readonly TimeSpan DefaultIdleTime = TimeSpan.FromSeconds(60);

    public string ModeName => ServerMode ? "server" : "user";

    /// <exception cref="ArgumentException">An argument is not known; the message says which.</exception>
    public static DaemonOptions Parse(IReadOnlyList<string> args)
    {
        DaemonOptions options = new();
        foreach (string arg in args)
        {
            if (arg == "--server") options = options with { ServerMode = true };
            else if (arg == "--exit-when-idle") options = options with { ExitWhenIdleAfter = DefaultIdleTime };
            else if (arg.StartsWith("--exit-when-idle=", StringComparison.Ordinal)
                && int.TryParse(arg["--exit-when-idle=".Length..], out int seconds) && seconds > 0)
                options = options with { ExitWhenIdleAfter = TimeSpan.FromSeconds(seconds) };
            else throw new ArgumentException($"Unknown argument: {arg}. Usage: ghd-daemon [--server] [--exit-when-idle[=seconds]]");
        }
        return options;
    }
}

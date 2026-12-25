using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GithubDownloader.Core.Installation;

/// <summary>
/// Runs package managers in a system unit of their own, so that an installation is finished even if the daemon that
/// started it is stopped, for example when the user logs out. The unit writes its output and result to files:
/// a pipe to the daemon would break with it, and package scripts fail when they cannot print.
/// </summary>
public static class SystemUnits
{
    private const string RunnerPath = "/usr/bin/systemd-run";

    [DllImport("libc")]
    private static extern uint geteuid();

    /// <summary>Set by the daemon. Other programs end only after their installations.</summary>
    public static bool Enabled { get; set; }

    public static bool Supported => OperatingSystem.IsLinux() && Directory.Exists("/run/systemd/system") && File.Exists(RunnerPath);

    /// <summary>For tests: use the user's service manager and no authorization.</summary>
    internal static bool UseUserManager { get; set; }

    /// <summary>Only root can write here, so no other user can redirect the unit's output with a link.</summary>
    internal static string ResultDirectory { get; set; } = "/run";

    internal static string NewName() => "ghd-install-" + Guid.NewGuid().ToString("N")[..12];
    internal static string LogPath(string unit) => Path.Join(ResultDirectory, unit + ".log");
    internal static string ExitPath(string unit) => Path.Join(ResultDirectory, unit + ".exit");

    /// <summary>Changes "pkexec|sudo [options] command" so that the command runs in the unit and the caller waits for it.</summary>
    internal static ProcessStartInfo Wrap(ProcessStartInfo start, string unit)
    {
        string[] arguments = start.ArgumentList.ToArray();
        int command = Array.FindIndex(arguments, argument => argument.StartsWith('/'));
        if (command < 0) throw new ArgumentException("The command must have a full path.", nameof(start));

        bool authorized = UseUserManager || geteuid() == 0;
        ProcessStartInfo wrapped = new()
        {
            FileName = authorized ? RunnerPath : start.FileName,
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = start.RedirectStandardInput && !authorized,
            UseShellExecute = false, CreateNoWindow = true
        };
        if (!authorized)
        {
            foreach (string argument in arguments[..command]) wrapped.ArgumentList.Add(argument);
            wrapped.ArgumentList.Add(RunnerPath);
        }
        if (UseUserManager) wrapped.ArgumentList.Add("--user");
        foreach (string argument in new[]
        {
            "--quiet", "--wait", "--collect", $"--unit={unit}", "--description=GitHub Downloader installation",
            // "append", because every process of the unit opens the file again and "truncate" would empty it each time.
            "-p", $"StandardOutput=append:{LogPath(unit)}", "-p", $"StandardError=append:{LogPath(unit)}",
            "-p", $"ExecStopPost=/bin/sh -c 'echo $$EXIT_CODE $$EXIT_STATUS > {ExitPath(unit)}'"
        }) wrapped.ArgumentList.Add(argument);
        // The unit does not inherit the language of the messages.
        if (Environment.GetEnvironmentVariable("LANG") is string { Length: > 0 } language) wrapped.ArgumentList.Add($"--setenv=LANG={language}");
        wrapped.ArgumentList.Add("--");
        // systemd replaces $NAME in arguments; $$ is a plain dollar sign.
        foreach (string argument in arguments[command..]) wrapped.ArgumentList.Add(argument.Replace("$", "$$"));
        return wrapped;
    }

    /// <summary>Reports the unit's output line by line until <paramref name="ended"/> completes.</summary>
    internal static async Task FollowOutputAsync(string unit, Task ended, Action<string> line)
    {
        StringBuilder partial = new();
        Decoder decoder = Encoding.UTF8.GetDecoder();
        long position = 0;
        while (true)
        {
            bool last = ended.IsCompleted;
            position = ReadOutput(unit, position, decoder, partial, line);
            if (last) break;
            await Task.WhenAny(ended, Task.Delay(200));
        }
        if (partial.Length > 0) line(partial.ToString());
    }

    private static long ReadOutput(string unit, long position, Decoder decoder, StringBuilder partial, Action<string> line)
    {
        string path = LogPath(unit);
        if (!File.Exists(path)) return position;
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.Position = position;
        byte[] bytes = new byte[8192];
        char[] characters = new char[8192];
        int count;
        while ((count = file.Read(bytes)) > 0)
        {
            int decoded = decoder.GetChars(bytes, 0, count, characters, 0);
            foreach (char character in characters.AsSpan(0, decoded))
            {
                if (character != '\n')
                {
                    partial.Append(character);
                    continue;
                }
                line(partial.ToString().TrimEnd('\r'));
                partial.Clear();
            }
        }
        return file.Position;
    }

    /// <summary>Waits for a unit that an earlier run of the program started. Null if its result is not known.</summary>
    internal static async Task<bool?> WaitForResultAsync(string unit, CancellationToken cancellation)
    {
        while (true)
        {
            bool active = await IsActiveAsync(unit, cancellation);
            // Read after asking for the state: the file is written before the unit ends.
            if (File.Exists(ExitPath(unit)))
            {
                string result = (await File.ReadAllTextAsync(ExitPath(unit), cancellation)).Trim();
                if (result.Length > 0) return result == "exited 0";
            }
            if (!active) return null;
            await Task.Delay(500, cancellation);
        }
    }

    private static async Task<bool> IsActiveAsync(string unit, CancellationToken cancellation)
    {
        ProcessStartInfo start = new("/usr/bin/systemctl") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (UseUserManager) start.ArgumentList.Add("--user");
        foreach (string argument in new[] { "show", "--property=ActiveState", "--value", unit + ".service" }) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        string state = await process.StandardOutput.ReadToEndAsync(cancellation);
        await process.WaitForExitAsync(cancellation);
        return state.Trim() is "active" or "activating" or "deactivating" or "reloading";
    }
}

using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using GithubDownloader.Core.Configuration;

namespace GithubDownloader.Client;

/// <summary>
/// Makes "sudo ghd" and "sudo Github-Downloader" work with the data and the daemon of the user who runs sudo. As root, the
/// program would find neither, and it would leave files in the user's home that the user cannot change. So it starts again
/// as that user. Only server mode needs root; there, root's own data is used (see <see cref="FileManager"/>).
/// </summary>
public static class SudoRerun
{
    private const string SetPriv = "/usr/bin/setpriv";

    internal sealed record SudoUser(uint Id, uint GroupId, string Name, string Home);

    // LPStr is UTF-8 on Linux.
    [DllImport("libc", SetLastError = true)]
    private static extern int execve([MarshalAs(UnmanagedType.LPStr)] string path,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] arguments,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] environment);

    /// <summary>
    /// Call before anything else, above all before writing files. Does not return if the program was started again: the
    /// new one takes the place of this process. Returns false, after saying why, if that was necessary but not possible.
    /// </summary>
    public static bool Run(string[] args)
    {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess || FileManager.HasCustomDataPath) return true;
        if (IsForRoot(args) || ServerMode.IsEnabled || FindUser(Environment.GetEnvironmentVariable, "/etc/passwd") is not SudoUser user) return true;

        Dictionary<string, string> variables = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value ?? "");
        ChangeEnvironment(variables, user, $"/run/user/{user.Id}");
        string?[] arguments = [.. Command(user, FindProgram(), args), null];
        string?[] environment = [.. variables.Select(variable => $"{variable.Key}={variable.Value}"), null];
        _ = execve(SetPriv, arguments, environment);
        Console.Error.WriteLine($"GitHub Downloader could not switch from root to {user.Name} ({Marshal.GetLastPInvokeErrorMessage()}). Run it without sudo.");
        return false;
    }

    /// <summary>Switching the mode changes the system.</summary>
    internal static bool IsForRoot(string[] args) => args is ["daemon", "mode", ..];

    /// <summary>Returns null without sudo and if root itself uses it.</summary>
    internal static SudoUser? FindUser(Func<string, string?> variable, string passwordFile)
    {
        if (!uint.TryParse(variable("SUDO_UID"), CultureInfo.InvariantCulture, out uint id) || id == 0) return null;
        // name:password:user:group:comment:home:shell. Accounts from a network directory are not in the file.
        string[]? account = File.ReadLines(passwordFile).Select(line => line.Split(':'))
            .FirstOrDefault(fields => fields.Length >= 7 && uint.TryParse(fields[2], CultureInfo.InvariantCulture, out uint other) && other == id);
        string? name = account?[0] ?? variable("SUDO_USER");
        string? home = account?[5] ?? variable("SUDO_HOME");
        return uint.TryParse(account?[3] ?? variable("SUDO_GID"), CultureInfo.InvariantCulture, out uint group)
            && !string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(home) ? new SudoUser(id, group, name, home) : null;
    }

    internal static string[] Command(SudoUser user, string[] program, string[] args) =>
        [SetPriv, $"--reuid={user.Id}", $"--regid={user.GroupId}", "--init-groups", "--", .. program, .. args];

    /// <summary>Restores what sudo changed or removed.</summary>
    internal static void ChangeEnvironment(Dictionary<string, string> variables, SudoUser user, string runtimeDirectory)
    {
        foreach (string name in variables.Keys.Where(name => name.StartsWith("SUDO_", StringComparison.Ordinal)).ToArray()) variables.Remove(name);
        variables["HOME"] = user.Home;
        variables["USER"] = variables["LOGNAME"] = user.Name;
        variables.Remove("XDG_RUNTIME_DIR");
        variables.Remove("DBUS_SESSION_BUS_ADDRESS");
        // Missing if the user is not logged in, for example in a container.
        if (!Directory.Exists(runtimeDirectory)) return;
        variables["XDG_RUNTIME_DIR"] = runtimeDirectory;
        string bus = Path.Join(runtimeDirectory, "bus");
        if (File.Exists(bus)) variables["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=" + bus;
    }

    private static string[] FindProgram()
    {
        string program = Environment.ProcessPath!;
        // Only root can read the files of an AppImage that root started.
        if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image && Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } folder
            && program.StartsWith(folder, StringComparison.Ordinal)) return [image];
        return Path.GetFileName(program) == "dotnet" ? [program, Path.GetFullPath(Environment.GetCommandLineArgs()[0])] : [program];
    }
}

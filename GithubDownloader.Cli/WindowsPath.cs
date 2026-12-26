using System.Security;
using GithubDownloader.Cli.Args;
using Microsoft.Win32;

namespace GithubDownloader.Cli;

/// <summary>
/// Adds this program's folder to the PATH of all users, or removes it. The Windows installer calls it, because the
/// installer's own texts have a limited length, which could cut off a long PATH.
/// </summary>
internal static class WindowsPath
{
    internal const string Command = "installer-path";
    private const string EnvironmentKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    internal static int Execute(string[] args, TextWriter error)
    {
        if (!OperatingSystem.IsWindows() || args is not [_, "add" or "remove"])
        {
            error.WriteLine("Only the Windows installer uses this command.");
            return CliArgs.Usage;
        }
        try
        {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(EnvironmentKey, writable: true) ?? throw new IOException("The registry key is missing.");
            // Read as it is stored: other programs' entries must keep their variables, such as %SystemRoot%.
            if (key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path)
                throw new IOException("The registry value is missing.");
            string changed = Change(path, AppContext.BaseDirectory, add: args[1] == "add");
            if (changed != path) key.SetValue("Path", changed, key.GetValueKind("Path"));
            return CliArgs.Success;
        }
        catch (Exception exception) when (exception is IOException or SecurityException or UnauthorizedAccessException)
        {
            error.WriteLine($"PATH could not be changed: {exception.Message}");
            return CliArgs.Failure;
        }
    }

    /// <summary>Leaves all other entries exactly as they are.</summary>
    internal static string Change(string path, string folder, bool add)
    {
        folder = Normalize(folder);
        string[] entries = path.Split(';');
        bool IsFolder(string entry) => Normalize(entry).Equals(folder, StringComparison.OrdinalIgnoreCase);
        if (!add) return string.Join(';', entries.Where(entry => !IsFolder(entry)));
        if (entries.Any(IsFolder)) return path;
        return path.Length == 0 || path.EndsWith(';') ? path + folder : $"{path};{folder}";
    }

    private static string Normalize(string entry) => entry.Trim().Trim('"').TrimEnd('\\', '/');
}

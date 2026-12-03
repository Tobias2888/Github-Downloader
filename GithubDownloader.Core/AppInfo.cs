using System.Diagnostics;
using System.Reflection;
using LoggerLib;

namespace GithubDownloader.Core;

public static class AppInfo
{
    public const string Name = "GitHub Downloader";
    public static readonly string Version = typeof(AppInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static readonly string CliName;

    static AppInfo()
    {
        CliName = Process.GetCurrentProcess().ProcessName;
    }

    /// <summary>
    /// Adds app name, version and start mode to the header of log files created afterwards.
    /// Call before <see cref="Logger.CreateFileAsync"/>.
    /// </summary>
    public static void ConfigureLogHeader(string startMode)
    {
        Logger.ClearHeaderInfo();
        Logger.AddHeaderInfo("App", Name);
        Logger.AddHeaderInfo("Version", Version);
        Logger.AddHeaderInfo("Start Mode", startMode);
    }
}

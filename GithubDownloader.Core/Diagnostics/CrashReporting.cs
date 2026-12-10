using System.Runtime.InteropServices;
using System.Text.Json;
using GithubDownloader.Core.Configuration;
using LoggerLib;
using Sentry;
using Sentry.Protocol;

namespace GithubDownloader.Core.Diagnostics;

/// <summary>
/// Sends anonymous crash reports to GlitchTip (Sentry protocol), only after the user agreed.
/// The choice is stored per machine in crash-reporting.json and shared by the desktop app, CLI and web UI.
/// </summary>
public static class CrashReporting
{
    public const string Dsn = "https://8059b2bb73364cd9b69b14c66c62b318@glitchtip.tobias.hofinga.at/1";
    public const string SecurityReportUri =
        "https://glitchtip.tobias.hofinga.at/api/1/security/?glitchtip_key=8059b2bb73364cd9b69b14c66c62b318";

    public const string ConsentQuestion = "Send anonymous crash reports?";
    public const string ConsentDetails =
        "GitHub Downloader can automatically send a report when it crashes or hits an unexpected error, so the problem can be fixed. " +
        "Reports contain the error, the stack trace, the app version and your operating system. " +
        "They do not contain your user name, computer name or personal access token, and your home folder path is removed. " +
        "You can change this at any time in the settings.";

    private static readonly string ConsentFilePath = Path.Join(FileManager.AppdataPath, "crash-reporting.json");
    private static readonly string HomeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly Lock Gate = new();
    private static IDisposable? _sdk;
    private static string _startMode = "unknown";

    /// <summary>True while reports are being sent.</summary>
    public static bool IsEnabled
    {
        get { lock (Gate) return _sdk is not null; }
    }

    /// <summary>Returns the saved choice, or null if the user has not been asked yet.</summary>
    public static bool? LoadConsent()
    {
        try
        {
            if (!File.Exists(ConsentFilePath)) return null;
            ConsentFile? file = JsonSerializer.Deserialize<ConsentFile>(File.ReadAllText(ConsentFilePath));
            return file?.Enabled;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _ = Logger.LogW($"Crash reporting consent could not be read ({exception.GetType().Name})");
            return null;
        }
    }

    /// <summary>Starts sending reports if the user agreed earlier. Call once at startup, after the logger is set up.</summary>
    public static void Initialize(string startMode)
    {
        _startMode = startMode;
        if (LoadConsent() == true) Start();
    }

    /// <summary>Saves the user's choice and starts or stops sending reports right away.</summary>
    public static void SetConsent(bool enabled)
    {
        ConsentFile file = new() { Enabled = enabled };
        Directory.CreateDirectory(FileManager.AppdataPath);
        AtomicFile.WriteAllText(ConsentFilePath, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        _ = Logger.LogI($"Crash reporting {(enabled ? "enabled" : "disabled")}");
        if (enabled) Start();
        else Stop();
    }

    /// <summary>Reports an exception that the app handled but that still points to a bug.</summary>
    public static void Capture(Exception exception)
    {
        if (IsEnabled) SentrySdk.CaptureException(exception);
    }

    private static void Start()
    {
        lock (Gate)
        {
            if (_sdk is not null) return;
            try
            {
                _sdk = SentrySdk.Init(options =>
                {
                    options.Dsn = Dsn;
                    options.Release = $"github-downloader@{AppInfo.Version}";
                    options.DefaultTags["start_mode"] = _startMode;
                    options.SendDefaultPii = false;
                    options.AutoSessionTracking = false;
                    options.IsGlobalModeEnabled = true;
                    options.MaxBreadcrumbs = 0;
                    options.AttachStacktrace = false;
                    options.SendClientReports = false;
                    options.DisableDiagnosticSourceIntegration();
                    // Keeps reports that could not be sent (e.g. offline, or the process exiting) for the next start.
                    options.CacheDirectoryPath = Path.Join(FileManager.AppdataPath, "crash-reports");
                    options.SetBeforeSend((SentryEvent sentryEvent, SentryHint _) => Anonymize(sentryEvent));
                });
            }
            catch (Exception exception)
            {
                _sdk = null;
                _ = Logger.LogE($"Crash reporting could not be started ({exception.GetType().Name})");
            }
        }
    }

    private static void Stop()
    {
        lock (Gate)
        {
            _sdk?.Dispose();
            _sdk = null;
        }
    }

    internal static SentryEvent Anonymize(SentryEvent sentryEvent)
    {
        sentryEvent.ServerName = null;
        sentryEvent.User = new SentryUser();
        sentryEvent.Contexts.Device.Name = null;
        DescribeSystem(sentryEvent.Contexts);
        if (sentryEvent.Message is not null)
        {
            sentryEvent.Message.Message = Scrub(sentryEvent.Message.Message);
            sentryEvent.Message.Formatted = Scrub(sentryEvent.Message.Formatted);
        }

        foreach (SentryException exception in sentryEvent.SentryExceptions ?? [])
        {
            exception.Value = Scrub(exception.Value);
            ScrubStackTrace(exception.Stacktrace);
        }

        foreach (SentryThread thread in sentryEvent.SentryThreads ?? [])
        {
            ScrubStackTrace(thread.Stacktrace);
        }

        return sentryEvent;
    }

    /// <summary>
    /// The SDK only sends the raw OS description and the (removed) machine name, which GlitchTip shows as
    /// "Unknown Operating System" and "Unknown Device". Adds the OS name, version and hardware facts instead.
    /// </summary>
    private static void DescribeSystem(SentryContexts contexts)
    {
        Sentry.Protocol.OperatingSystem os = contexts.OperatingSystem;
        (string name, string? version) = OperatingSystemInfo.Value;
        os.Name ??= name;
        os.Version ??= version;
        if (System.OperatingSystem.IsLinux()) os.KernelVersion ??= Environment.OSVersion.Version.ToString();

        Device device = contexts.Device;
        device.Family ??= _startMode == "web" ? "Server" : "Desktop";
        device.Model ??= $"{RuntimeInformation.OSArchitecture} computer";
        device.Architecture ??= RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        device.ProcessorCount ??= Environment.ProcessorCount;
    }

    private static readonly Lazy<(string Name, string? Version)> OperatingSystemInfo = new(ReadOperatingSystemInfo);

    private static (string Name, string? Version) ReadOperatingSystemInfo()
    {
        string version = Environment.OSVersion.Version.ToString();
        if (System.OperatingSystem.IsWindows()) return ("Windows", version);
        if (System.OperatingSystem.IsMacOS()) return ("macOS", version);
        if (!System.OperatingSystem.IsLinux()) return (RuntimeInformation.OSDescription, null);

        try
        {
            // e.g. NAME="Arch Linux" without VERSION_ID (rolling release), or NAME="Ubuntu" VERSION_ID="24.04".
            Dictionary<string, string> values = File.ReadAllLines("/etc/os-release")
                .Select(line => line.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => parts[1].Trim('"'));
            string name = values.TryGetValue("NAME", out string? distribution) ? distribution : "Linux";
            return (name, values.TryGetValue("VERSION_ID", out string? versionId) ? versionId : version);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ("Linux", version);
        }
    }

    private static void ScrubStackTrace(SentryStackTrace? stackTrace)
    {
        if (stackTrace is null) return;
        foreach (SentryStackFrame frame in stackTrace.Frames)
        {
            frame.FileName = Scrub(frame.FileName);
            frame.AbsolutePath = Scrub(frame.AbsolutePath);
        }
    }

    /// <summary>Replaces the user's home folder, which usually contains the user name, with "~".</summary>
    internal static string? Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(HomeDirectory)) return text;
        return text.Replace(HomeDirectory, "~", System.OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    private sealed class ConsentFile
    {
        public bool? Enabled { get; set; }
    }
}

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using GithubDownloader.Core.Configuration;
using LoggerLib;

namespace GithubDownloader.Core.Diagnostics;

/// <summary>
/// Sends crash reports, and if the user chose so the app's log, to Crashdesk. Nothing is sent before
/// the user has chosen. The choice is stored per machine and shared by the desktop app, CLI and web UI.
/// </summary>
public static class CrashReporting
{
    public const string ConsentQuestion = "Send crash reports and logs?";
    public const string ConsentDetails =
        "GitHub Downloader can send a report when it crashes or hits an unexpected error, so the problem can be fixed. " +
        "Crash reports contain the error, where in the program it happened, the app version and your operating system. " +
        "The error text can contain file paths and names. " +
        "If you also send logs, they show what the app did and contain personal data: repository, file and folder names, " +
        "package manager output, user names, this computer's network addresses, the user names and IP addresses of everyone who logs in to the web UI, and the IP addresses of failed logins. " +
        "They carry a random ID of this installation, and the current log is sent from its start, including what was logged before you agreed. " +
        "The home folder of the account the app runs as is shown as ~. The app does not log passwords or your access tokens. " +
        "Everything goes to the Crashdesk server of Tobias Hofinger (Austria, github.flashy834@passmail.net), who uses it to fix errors and deletes it after 90 days, " +
        "or to another Crashdesk server if you set one. That server also sees your IP address. " +
        "You can change this at any time in the settings.";

    /// <summary>Says who is responsible, the legal basis, how long data is kept and the user's rights.</summary>
    public const string PrivacyNotice = "https://github.com/Tobias2888/Github-Downloader/blob/main/docs/privacy.md";

    /// <summary>Crashdesk's rules for a stack frame; other characters are replaced.</summary>
    private static readonly Regex FrameCharacters = new(@"[^\w .+\-~:<>,*&()\[\]/@$]", RegexOptions.Compiled);
    private static readonly Regex Version = new(@"^\d{1,3}\.\d{1,3}\.\d{1,3}", RegexOptions.Compiled);
    private const string FrameMarker = "GithubDownloader";
    private const int MaxFrames = 64;
    private const int MaxReportsPerRun = 10;
    private const int MaxWaitingReports = 50;
    private static readonly TimeSpan MaxReportAge = TimeSpan.FromDays(30);

    private static readonly string HomeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly DateTime ProcessStart = DateTime.UtcNow;
    private static readonly Lock Gate = new();
    private static readonly HashSet<string> ReportedThisRun = [];
    private static DiagnosticsSettings _settings = new(null, null, Guid.NewGuid().ToString("N"));
    private static LogShipper? _logShipper;
    private static string _startMode = "unknown";
    private static bool _initialized;

    internal static string OutboxPath => Path.Join(FileManager.AppdataPath, "crashdesk-outbox");

    /// <summary>The current choice and server.</summary>
    public static DiagnosticsSettings Settings
    {
        get { lock (Gate) return _settings; }
    }

    /// <summary>True while crash reports are sent: the user agreed and there is a server.</summary>
    public static bool IsEnabled
    {
        get { lock (Gate) return _settings.Level is DiagnosticsLevel.Crashes or DiagnosticsLevel.CrashesAndLogs && _settings.Server is not null; }
    }

    /// <summary>One sentence for settings screens: what is sent, and where.</summary>
    public static string Describe(DiagnosticsSettings settings)
    {
        string where = settings.CustomServer is null ? "the built-in Crashdesk server" : "your Crashdesk server";
        if (settings.Level is DiagnosticsLevel.Crashes or DiagnosticsLevel.CrashesAndLogs && settings.Server is null)
            return "Nothing is sent: enter a Crashdesk server.";
        return settings.Level switch
        {
            DiagnosticsLevel.Crashes => $"Crash reports are sent to {where}.",
            DiagnosticsLevel.CrashesAndLogs => $"Crash reports and logs are sent to {where}.",
            DiagnosticsLevel.Off => "Nothing is sent.",
            _ => "Nothing is sent until you choose."
        };
    }

    /// <summary>The ID that logs of this installation carry, for asking for their deletion; null if none was saved yet.</summary>
    public static string? SavedInstallId => DiagnosticsSettings.Load() is { IsInstallIdSaved: true } settings ? settings.InstallId : null;

    /// <summary>Returns the saved choice, or null if the user has not chosen yet.</summary>
    public static DiagnosticsLevel? LoadLevel() => DiagnosticsSettings.Load().Level;

    /// <summary>
    /// Starts sending, if the user agreed earlier, and sends crash reports left from earlier runs.
    /// Call once at startup, after the logger has created its file.
    /// </summary>
    public static void Initialize(string startMode)
    {
        lock (Gate)
        {
            _startMode = startMode;
            _settings = DiagnosticsSettings.Load();
            if (_initialized) return;
            _initialized = true;
        }

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        RemoveGlitchTipCache();
        Apply();
    }

    /// <summary>Saves the user's choice and starts or stops sending right away.</summary>
    /// <param name="customServer">A Crashdesk address of the user's own server, or null/empty for the built-in one.</param>
    /// <exception cref="ArgumentException">The custom server is not a Crashdesk app address; the message says why.</exception>
    public static void Save(DiagnosticsLevel level, string? customServer)
    {
        string? server = null;
        if (!string.IsNullOrWhiteSpace(customServer) && !DiagnosticsSettings.TryParseServer(customServer, out server, out string error))
            throw new ArgumentException(error, nameof(customServer));

        DiagnosticsSettings settings;
        lock (Gate)
        {
            settings = DiagnosticsSettings.Load() with { Level = level, CustomServer = server, IsInstallIdSaved = true };
            Directory.CreateDirectory(FileManager.AppdataPath);
            settings.Save();
            _settings = settings;
        }
        _ = Logger.LogI($"Crash reporting set to {level}{(server is null ? "" : " with a custom server")}");
        Apply();
    }

    /// <summary>Applies a choice that another program of this user saved.</summary>
    public static void Reload()
    {
        DiagnosticsSettings settings = DiagnosticsSettings.Load();
        lock (Gate)
        {
            if (_settings == settings) return;
            _settings = settings;
        }
        _ = Logger.LogI("Crash reporting was changed by another program");
        Apply();
    }

    /// <summary>The level's name in the daemon's API, or null if the user has not chosen.</summary>
    public static string? LevelName(DiagnosticsLevel? level) => level switch
    {
        DiagnosticsLevel.Off => "off",
        DiagnosticsLevel.Crashes => "crashes",
        DiagnosticsLevel.CrashesAndLogs => "crashesAndLogs",
        _ => null
    };

    /// <summary>Saves only the level, keeping the server.</summary>
    public static void SetLevel(DiagnosticsLevel level) => Save(level, DiagnosticsSettings.Load().CustomServer);

    /// <summary>Reports an exception that the app handled but that still points to a bug.</summary>
    public static void Capture(Exception exception) => Capture(exception, waitForSending: false);

    private static void Capture(Exception exception, bool waitForSending)
    {
        string? server;
        string json;
        string path;
        lock (Gate)
        {
            server = _settings.Server;
            if (!IsEnabledLocked() || server is null || ReportedThisRun.Count >= MaxReportsPerRun) return;
            CrashReport report = CreateReport(exception, _startMode);
            // The same error from the same place is reported once per run.
            if (!ReportedThisRun.Add($"{report.Message}|{report.Stack[0]}")) return;
            json = JsonSerializer.Serialize(report, CrashReport.JsonOptions);
            path = Path.Join(OutboxPath, $"{report.Id}.json");
        }

        try
        {
            // Kept until Crashdesk stored it, so a report survives being offline or the process ending.
            Directory.CreateDirectory(OutboxPath);
            AtomicFile.WriteAllText(path, json);
        }
        catch (Exception writeException) when (writeException is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogW($"Crash report could not be saved ({writeException.GetType().Name})");
        }

        Task sending = SendOutboxAsync(server);
        if (waitForSending) sending.Wait(TimeSpan.FromSeconds(5));
    }

    private static bool IsEnabledLocked() =>
        _settings.Level is DiagnosticsLevel.Crashes or DiagnosticsLevel.CrashesAndLogs && _settings.Server is not null;

    private static readonly SemaphoreSlim OutboxLock = new(1, 1);

    /// <summary>Sends every waiting report, oldest first. Reports Crashdesk refused are dropped.</summary>
    private static async Task SendOutboxAsync(string server)
    {
        if (!await OutboxLock.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            if (!Directory.Exists(OutboxPath)) return;
            List<FileInfo> waiting = new DirectoryInfo(OutboxPath).GetFiles("*.json").OrderBy(file => file.LastWriteTimeUtc).ToList();
            foreach (FileInfo old in waiting.Where(file => DateTime.UtcNow - file.LastWriteTimeUtc > MaxReportAge).Concat(waiting.SkipLast(MaxWaitingReports)).Distinct().ToList())
            {
                old.Delete();
                waiting.Remove(old);
            }

            foreach (FileInfo file in waiting)
            {
                string json = await File.ReadAllTextAsync(file.FullName).ConfigureAwait(false);
                SendResult result = await CrashdeskClient.SendCrashAsync(server, json, CancellationToken.None).ConfigureAwait(false);
                if (result == SendResult.Later)
                {
                    _ = Logger.LogI("Crash report not sent yet; it is sent later");
                    return;
                }
                if (result == SendResult.Refused) _ = Logger.LogW("Crashdesk refused a crash report");
                else _ = Logger.LogI("Crash report sent");
                file.Delete();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogW($"Crash reports could not be sent ({exception.GetType().Name})");
        }
        finally
        {
            OutboxLock.Release();
        }
    }

    private static void Apply()
    {
        DiagnosticsSettings settings = Settings;
        bool crashes = settings.Level is DiagnosticsLevel.Crashes or DiagnosticsLevel.CrashesAndLogs && settings.Server is not null;
        bool logs = settings.Level == DiagnosticsLevel.CrashesAndLogs && settings.Server is not null;

        if (crashes) _ = Task.Run(() => SendOutboxAsync(settings.Server!));

        lock (Gate)
        {
            if (logs && (_logShipper is null || _logShipper.Server != settings.Server))
            {
                _logShipper?.Dispose();
                _logShipper = LogShipper.TryStart(settings.Server!, settings.InstallId, SystemDescription(_startMode));
            }
            else if (!logs && _logShipper is not null)
            {
                _logShipper.Dispose();
                _logShipper = null;
            }
            if (!logs) LogShipper.ForgetPendingFiles();
        }
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is not Exception exception) return;
        // The process ends right after this: send now, or at least keep the report for the next start.
        Capture(exception, waitForSending: e.IsTerminating);
        if (e.IsTerminating) FlushLogs();
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) => Capture(e.Exception);

    private static void OnProcessExit(object? sender, EventArgs e) => FlushLogs();

    private static void FlushLogs()
    {
        LogShipper? shipper;
        lock (Gate) shipper = _logShipper;
        shipper?.Flush(TimeSpan.FromSeconds(3));
    }

    /// <summary>Removes reports the GlitchTip (Sentry) SDK of earlier versions kept; they cannot be sent to Crashdesk.</summary>
    private static void RemoveGlitchTipCache()
    {
        try
        {
            string old = Path.Join(FileManager.AppdataPath, "crash-reports");
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    internal static CrashReport CreateReport(Exception exception, string startMode)
    {
        // The root cause first: Crashdesk groups reports by their top frames.
        List<Exception> chain = [];
        for (Exception? current = exception; current is not null && chain.Count < 8; current = current.InnerException)
            chain.Add(current is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : current);
        chain.Reverse();
        Exception root = chain[0];

        List<string> stack = [];
        for (int index = 0; index < chain.Count; index++)
        {
            if (index > 0) stack.Add(Frame($"--- wrapped in {chain[index].GetType().FullName}"));
            stack.AddRange(Frames(chain[index]));
        }
        stack = stack.Where(frame => frame.Length > 0).Take(MaxFrames).ToList();
        if (!stack.Any(frame => frame.Contains(FrameMarker, StringComparison.OrdinalIgnoreCase)))
        {
            // Crashdesk only accepts reports with a frame of the app; this one says where it was caught.
            string caughtIn = Frame($"{FrameMarker}.Diagnostics.CrashReporting (caught in the {startMode} app)");
            if (stack.Count >= MaxFrames) stack[^1] = caughtIn;
            else stack.Add(caughtIn);
        }

        string message = $"{root.GetType().FullName}: {Scrub(root.Message)}";
        if (!ReferenceEquals(root, exception)) message += $" (in {exception.GetType().FullName})";
        Match version = Version.Match(AppInfo.Version);

        return new CrashReport(
            Format: 1,
            Id: Guid.NewGuid().ToString(),
            Version: version.Success ? version.Value : "0.0.0",
            System: Cut(SystemDescription(startMode), 300),
            Seconds: (int)Math.Clamp((DateTime.UtcNow - ProcessStart).TotalSeconds, 0, 366 * 86400),
            Reason: "exception",
            Message: Cut(Printable(message), 300),
            Stack: stack);
    }

    private static IEnumerable<string> Frames(Exception exception)
    {
        string? trace = exception.StackTrace;
        if (string.IsNullOrEmpty(trace)) return [];
        // "   at Namespace.Type.Method(String path) in /home/me/src/File.cs:line 12"
        return trace.Split('\n')
            .Select(line => line.Trim())
            // Async code adds "--- End of stack trace from previous location ---" between parts: no frame.
            .Where(line => line.Length > 0 && !line.StartsWith("---", StringComparison.Ordinal))
            .Select(line => line.StartsWith("at ", StringComparison.Ordinal) ? line[3..] : line)
            .Select(line => Frame(Scrub(line) ?? ""));
    }

    private static string Frame(string text) => Cut(FrameCharacters.Replace(text.Replace('\\', '/'), "_"), 300);

    private static string Cut(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)] + "…";

    private static string Printable(string text) => new(text.Select(character => char.IsControl(character) ? ' ' : character).ToArray());

    /// <summary>For example "Arch Linux (X64), desktop".</summary>
    internal static string SystemDescription(string startMode)
    {
        (string name, string? version) = OperatingSystemInfo.Value;
        string system = version is null ? name : $"{name} {version}";
        return $"{system} ({RuntimeInformation.OSArchitecture}), {startMode}";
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
            return (name, values.TryGetValue("VERSION_ID", out string? versionId) ? versionId : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ("Linux", version);
        }
    }

    /// <summary>Replaces the home folder of the account the program runs as with "~". Other user names stay, as the consent text says.</summary>
    internal static string? Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(HomeDirectory)) return text;
        return text.Replace(HomeDirectory, "~", System.OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }
}

/// <summary>A crash report in Crashdesk's format: exactly these fields.</summary>
internal sealed record CrashReport(int Format, string Id, string Version, string System, int Seconds, string Reason, string Message, List<string> Stack)
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

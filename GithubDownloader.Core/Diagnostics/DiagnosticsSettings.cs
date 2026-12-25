using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GithubDownloader.Core.Configuration;
using LoggerLib;

namespace GithubDownloader.Core.Diagnostics;

/// <summary>What GitHub Downloader may send to Crashdesk.</summary>
public enum DiagnosticsLevel
{
    /// <summary>Nothing is sent.</summary>
    Off,
    /// <summary>Crash reports and unexpected errors.</summary>
    Crashes,
    /// <summary>Crash reports and the app's log.</summary>
    CrashesAndLogs
}

/// <summary>The user's choice, stored per machine and shared by the desktop app, CLI and web UI.</summary>
/// <param name="Level">Null until the user has chosen.</param>
/// <param name="CustomServer">A self-hosted Crashdesk app address, or null for the built-in server.</param>
public sealed record DiagnosticsSettings(DiagnosticsLevel? Level, string? CustomServer, string InstallId)
{
    /// <summary>
    /// The Crashdesk address reports go to when no custom server is set: the crash report address of the
    /// GitHub Downloader app, as its settings page in Crashdesk shows it. Empty: no built-in server, so nothing
    /// is sent until a custom server is entered. The app key in it is public by design: it only says which app a
    /// report belongs to.
    /// </summary>
    public const string DefaultServer = "https://crashdesk.tobias.hofinga.at/v1/apps/NqjswMZrsEdAJS9U23aTGzgc59jv1FwC/crash";

    /// <summary>False if <see cref="InstallId"/> was only made up for this run.</summary>
    public bool IsInstallIdSaved { get; init; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static string FilePath => Path.Join(FileManager.AppdataPath, "crash-reporting.json");

    /// <summary>The Crashdesk app address in use (ending in /v1/apps/&lt;key&gt;), or null if there is none.</summary>
    public string? Server => CustomServer ?? (TryParseServer(DefaultServer, out string? server, out string _) ? server : null);

    public static DiagnosticsSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                StoredSettings? stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (stored is not null)
                {
                    // Before Crashdesk the file only held "Enabled": true meant crash reports, false nothing.
                    DiagnosticsLevel? level = stored.Level ?? stored.Enabled switch
                    {
                        true => DiagnosticsLevel.Crashes,
                        false => DiagnosticsLevel.Off,
                        null => null
                    };
                    string? server = stored.Server is not null && TryParseServer(stored.Server, out string? parsed, out string _) ? parsed : null;
                    return new DiagnosticsSettings(level, server, ValidInstallId(stored.Install)) { IsInstallIdSaved = Guid.TryParse(stored.Install, out _) };
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _ = Logger.LogW($"Crash reporting settings could not be read ({exception.GetType().Name})");
        }
        return new DiagnosticsSettings(null, null, ValidInstallId(null));
    }

    internal void Save()
    {
        StoredSettings stored = new() { Level = Level, Server = CustomServer, Install = InstallId };
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(stored, JsonOptions));
    }

    private static readonly Regex AppKey = new("^[A-Za-z0-9_-]{8,128}$", RegexOptions.Compiled);

    /// <summary>
    /// Reads a Crashdesk address as its app settings page shows it, such as
    /// https://crashes.example.org/v1/apps/&lt;key&gt;/crash (with or without /crash or /logs).
    /// </summary>
    /// <param name="server">The app address without the trailing /crash, e.g. https://crashes.example.org/v1/apps/&lt;key&gt;.</param>
    public static bool TryParseServer(string? input, out string? server, out string error)
    {
        server = null;
        error = "Paste the crash report address from the app's settings page in Crashdesk, like https://crashes.example.org/v1/apps/<key>/crash.";
        if (string.IsNullOrWhiteSpace(input) || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            error = "The address must start with https:// (http:// only works for this computer).";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo)) return false;

        List<string> segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count > 0 && segments[^1] is "crash" or "logs" or "logfile") segments.RemoveAt(segments.Count - 1);
        if (segments.Count < 3 || segments[^3] != "v1" || segments[^2] != "apps" || !AppKey.IsMatch(segments[^1])) return false;

        server = $"{uri.Scheme}://{uri.Authority}/{string.Join('/', segments)}";
        error = "";
        return true;
    }

    private static string ValidInstallId(string? installId) =>
        Guid.TryParse(installId, out Guid id) ? id.ToString("N") : Guid.NewGuid().ToString("N");

    private sealed class StoredSettings
    {
        /// <summary>Written by versions before Crashdesk; only read.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Enabled { get; set; }

        public DiagnosticsLevel? Level { get; set; }

        public string? Server { get; set; }

        /// <summary>A random id, so that logs of one installation can be told apart. Says nothing about the machine.</summary>
        public string? Install { get; set; }
    }
}

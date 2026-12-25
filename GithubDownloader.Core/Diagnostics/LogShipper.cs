using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoggerLib;

namespace GithubDownloader.Core.Diagnostics;

/// <summary>
/// Sends this run's log to Crashdesk: its lines to /logs every 30 seconds (searchable, live), and the whole file to
/// /logfile when the process ends. A file that could not be uploaded then (process killed, offline, over the
/// hourly limit) is uploaded at the next start. When the logger starts a new file, the finished one is uploaded
/// and sending continues with the new one. The header with the computer name is left out, and the home folder is
/// replaced with "~".
/// </summary>
internal sealed partial class LogShipper : IDisposable
{
    private const int MaxEntriesPerBatch = 500;
    private const int MaxBatchBytes = 900 * 1024;
    private const int MaxWaitingEntries = 5000;
    private const int MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxPendingFiles = 20;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private string _logFile;
    private DateOnly _logDate;
    private readonly string _installId;
    private readonly string _system;
    private readonly string _session = Guid.NewGuid().ToString("N");
    private readonly List<LogEntry> _waiting = [];
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly Timer _timer;
    private long _offset;
    private bool _inHeader = true;
    private DateTimeOffset? _lastTime;
    private bool _stopped;
    private int _fileUploadStarted;

    /// <summary>Markers of versions in which all apps shared one log folder; only read.</summary>
    private static string PendingFilesRoot => Path.Join(CrashReporting.OutboxPath, "logfiles");

    /// <summary>
    /// One marker per log file still to be uploaded as a whole; it holds the file's path. Each app has its own
    /// folder: file names repeat between apps, and one app must not upload the file another is still writing.
    /// </summary>
    private static string PendingFilesPath => Path.Join(PendingFilesRoot, Path.GetFileName(Path.TrimEndingDirectorySeparator(Logger.LogDir ?? "")));

    internal string Server { get; }

    internal sealed record LogEntry(string Time, string Level, string Message);

    [GeneratedRegex(@"^\[(\d{2}):(\d{2}):(\d{2})\] \[(\w+)\] --- (.*)$")]
    private static partial Regex LinePattern();

    private LogShipper(string server, string logFile, DateOnly logDate, string installId, string system, bool startTimer = true)
    {
        Server = server;
        _logFile = logFile;
        _logDate = logDate;
        _installId = installId;
        _system = system;
        _timer = new Timer(_ => _ = SendAsync(), null, startTimer ? TimeSpan.FromSeconds(5) : Timeout.InfiniteTimeSpan, Interval);
    }

    /// <summary>Only parses lines; sends nothing.</summary>
    internal static LogShipper ForTests(DateOnly logDate, string logFile = "") =>
        new("https://localhost/v1/apps/test", logFile, logDate, "test", "test", startTimer: false);

    internal IReadOnlyList<LogEntry> WaitingEntries => _waiting;

    /// <summary>Starts sending this process's log file, or returns null when there is none.</summary>
    internal static LogShipper? TryStart(string server, string installId, string system)
    {
        string? logFile = Logger.CurrentFilePath;
        if (logFile is null)
        {
            _ = Logger.LogW("Logs are not sent: the log file was not found");
            return null;
        }
        _ = Logger.LogI("Logs are sent to Crashdesk");
        LogShipper shipper = new(server, logFile, DateOf(logFile), installId, system);
        shipper.MarkPending();
        _ = Task.Run(shipper.UploadEarlierFilesAsync);
        return shipper;
    }

    private static DateOnly DateOf(string logFile)
    {
        string name = Path.GetFileNameWithoutExtension(logFile);
        return name.Length >= 10 && DateOnly.TryParseExact(name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date
            : DateOnly.FromDateTime(DateTime.Now);
    }

    /// <summary>Reads the lines added since the last time, also across a change to a new log file.</summary>
    internal void Collect(string? currentFile)
    {
        if (currentFile is null || currentFile == _logFile)
        {
            ReadNewLines();
            return;
        }

        // The logger no longer writes to the old file, so this reads the rest of it.
        string finished = _logFile;
        try { ReadNewLines(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        _logFile = currentFile;
        _logDate = DateOf(currentFile);
        _lastTime = null;
        _offset = 0;
        _inHeader = true;
        MarkPending();
        _ = Task.Run(() => UploadFileAsync(finished));
        ReadNewLines();
    }

    /// <summary>At the end of the process: sends the waiting lines and the whole file, for at most the given time.</summary>
    internal void Flush(TimeSpan timeout)
    {
        try
        {
            Task lines = SendAsync();
            // Once per run: a crash and the following exit must not upload the file twice.
            Task file = Interlocked.Exchange(ref _fileUploadStarted, 1) == 0
                ? UploadFileAsync(Logger.CurrentFilePath ?? _logFile) : Task.CompletedTask;
            Task.WhenAll(lines, file).Wait(timeout);
        }
        catch (AggregateException) { }
    }

    /// <summary>Logs are no longer sent: files of earlier runs are not uploaded either.</summary>
    internal static void ForgetPendingFiles()
    {
        try
        {
            if (Directory.Exists(PendingFilesRoot)) Directory.Delete(PendingFilesRoot, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private static string MarkerFor(string logFile) => Path.Join(PendingFilesPath, Path.GetFileName(logFile) + ".pending");

    private void MarkPending()
    {
        try
        {
            Directory.CreateDirectory(PendingFilesPath);
            File.WriteAllText(MarkerFor(_logFile), _logFile);
            List<FileInfo> markers = new DirectoryInfo(PendingFilesPath).GetFiles("*.pending").OrderBy(file => file.LastWriteTimeUtc).ToList();
            foreach (FileInfo old in markers.SkipLast(MaxPendingFiles)) old.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogW($"Log file could not be marked for upload ({exception.GetType().Name})");
        }
    }

    /// <summary>Uploads the files of earlier runs that ended before their file was uploaded.</summary>
    private async Task UploadEarlierFilesAsync()
    {
        try
        {
            IEnumerable<FileInfo> markers = new[] { PendingFilesRoot, PendingFilesPath }.Distinct().Where(Directory.Exists)
                .SelectMany(path => new DirectoryInfo(path).GetFiles("*.pending")).OrderBy(file => file.LastWriteTimeUtc);
            foreach (FileInfo marker in markers.ToList())
            {
                string logFile = (await File.ReadAllTextAsync(marker.FullName).ConfigureAwait(false)).Trim();
                if (logFile == _logFile) continue;
                if (!File.Exists(logFile))
                {
                    marker.Delete();
                    continue;
                }
                if (!await UploadFileAsync(logFile).ConfigureAwait(false)) return;
                marker.Delete();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogW($"Earlier log files could not be uploaded ({exception.GetType().Name})");
        }
    }

    /// <summary>Returns false if Crashdesk asked to try again later; the file then stays marked.</summary>
    private async Task<bool> UploadFileAsync(string logFile)
    {
        if (_stopped) return true;
        try
        {
            byte[] text = FileText(await ReadSharedAsync(logFile).ConfigureAwait(false));
            SendResult result = await CrashdeskClient.SendLogFileAsync(Server, text, Path.GetFileName(logFile), _system, _installId,
                CancellationToken.None).ConfigureAwait(false);
            if (result == SendResult.Later) return false;
            File.Delete(MarkerFor(logFile));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static async Task<string> ReadSharedAsync(string path)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The file as it is sent: without the header's computer name, the home folder as "~", and at most its last
    /// 2 MB.
    /// </summary>
    internal static byte[] FileText(string content)
    {
        StringBuilder text = new();
        bool inHeader = true;
        foreach (string line in content.Split('\n'))
        {
            if (inHeader && LinePattern().IsMatch(line.TrimEnd('\r'))) inHeader = false;
            if (inHeader && line.StartsWith("Machine:", StringComparison.Ordinal)) continue;
            text.Append(CrashReporting.Scrub(line)).Append('\n');
        }
        if (text.Length > 0) text.Length--;

        byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
        if (bytes.Length <= MaxFileBytes) return bytes;

        const string Note = "[Earlier lines are left out: the log file is larger than 2 MB.]\n";
        int start = bytes.Length - (MaxFileBytes - Encoding.UTF8.GetByteCount(Note));
        int lineStart = Array.IndexOf(bytes, (byte)'\n', start);
        start = lineStart < 0 ? start : lineStart + 1;
        return [.. Encoding.UTF8.GetBytes(Note), .. bytes.AsSpan(start)];
    }

    private async Task SendAsync()
    {
        if (_stopped || !await _sending.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            Collect(Logger.CurrentFilePath);
            while (_waiting.Count > 0 && !_stopped)
            {
                int count = BatchSize();
                string json = BatchJson(_waiting.Take(count));
                SendResult result = await CrashdeskClient.SendLogsAsync(Server, json, CancellationToken.None).ConfigureAwait(false);
                // Later: keep the lines for the next attempt. Refused: they would be refused again.
                if (result == SendResult.Later) return;
                _waiting.RemoveRange(0, count);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The file may be gone (log retention); nothing to send then.
        }
        finally
        {
            _sending.Release();
        }
    }

    private int BatchSize()
    {
        int count = Math.Min(_waiting.Count, MaxEntriesPerBatch);
        while (count > 1 && Encoding.UTF8.GetByteCount(BatchJson(_waiting.Take(count))) > MaxBatchBytes) count /= 2;
        return count;
    }

    private string BatchJson(IEnumerable<LogEntry> entries) => JsonSerializer.Serialize(new
    {
        version = AppInfo.Version,
        system = _system,
        install = _installId,
        session = _session,
        entries = entries.Select(entry => new { time = entry.Time, level = entry.Level, message = entry.Message })
    });

    /// <summary>Reads complete lines added since the last time; lines without a prefix continue the line before.</summary>
    private void ReadNewLines()
    {
        using FileStream stream = new(_logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length <= _offset) return;
        stream.Seek(_offset, SeekOrigin.Begin);
        byte[] buffer = new byte[stream.Length - _offset];
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        int end = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
        if (end < 0) return;
        _offset += end + 1;

        foreach (string line in Encoding.UTF8.GetString(buffer, 0, end).Split('\n'))
        {
            LogEntry? entry = Parse(line);
            if (entry is not null)
            {
                _inHeader = false;
                _waiting.Add(entry);
            }
            else if (!_inHeader && _waiting.Count > 0 && line.Length > 0)
            {
                LogEntry last = _waiting[^1];
                _waiting[^1] = last with { Message = last.Message + "\n" + (CrashReporting.Scrub(line) ?? "") };
            }
            // Lines before a file's first entry are its header, which names the computer: never sent.
        }
        if (_waiting.Count > MaxWaitingEntries) _waiting.RemoveRange(0, _waiting.Count - MaxWaitingEntries);
    }

    internal LogEntry? Parse(string line)
    {
        Match match = LinePattern().Match(line.TrimEnd('\r'));
        if (!match.Success) return null;
        TimeOnly clock = new(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        DateTime local = _logDate.ToDateTime(clock, DateTimeKind.Local);
        DateTimeOffset time = new(local);
        // The log only has the time of day: a run past midnight continues on the next day.
        while (_lastTime is DateTimeOffset last && time < last - TimeSpan.FromHours(1)) time = time.AddDays(1);
        _lastTime = time;

        string level = match.Groups[4].Value switch
        {
            "Debug" => "debug",
            "Warning" => "warning",
            "Error" => "error",
            "System" => "notice",
            _ => "info"
        };
        return new LogEntry(time.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), level,
            CrashReporting.Scrub(match.Groups[5].Value) ?? "");
    }

    public void Dispose()
    {
        _stopped = true;
        _timer.Dispose();
    }
}

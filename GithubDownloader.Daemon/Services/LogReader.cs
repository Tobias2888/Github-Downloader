using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GithubDownloader.Core.Contracts;
using LoggerLib;
using LogLevel = LoggerLib.LogLevel;

namespace GithubDownloader.Daemon.Services;

/// <summary>Reads the daemon's log files back into entries; an entry can span several lines, such as a stack trace.</summary>
public static partial class LogReader
{
    [GeneratedRegex(@"^\[(\d\d:\d\d:\d\d)\] \[(\w+)\] --- (?:\[job (\w+) \w+\] )?(.*)$", RegexOptions.Singleline)]
    private static partial Regex EntryPattern();

    /// <exception cref="ArgumentException">There is no such level.</exception>
    public static LogLevel ParseLevel(string? level) => level?.ToLowerInvariant() switch
    {
        null or "" or "info" => LogLevel.Info,
        "warning" => LogLevel.Warning,
        "error" => LogLevel.Error,
        _ => throw new ArgumentException("Choose the level info, warning or error.")
    };

    public static List<LogEntryResponse> ReadLast(string? job, LogLevel level, int limit)
    {
        List<List<LogEntryResponse>> files = [];
        int count = 0;
        foreach (string path in Files().Reverse())
        {
            List<LogEntryResponse> entries = Parse(path, ReadText(path, 0, out long _)).Where(entry => Matches(entry, job, level)).ToList();
            files.Insert(0, entries);
            count += entries.Count;
            if (count >= limit) break;
        }
        return files.SelectMany(entries => entries).TakeLast(limit).ToList();
    }

    /// <summary>Oldest first. Files of one day are numbered, so their names alone do not sort by age.</summary>
    internal static IEnumerable<string> Files()
    {
        string? directory = Path.GetDirectoryName(Logger.CurrentFilePath);
        if (directory is null) return [];
        return Directory.GetFiles(directory, "*.log")
            .Select(path => (Path: path, Name: Path.GetFileNameWithoutExtension(path)))
            .Where(file => file.Name.Length >= 10)
            .OrderBy(file => file.Name[..10], StringComparer.Ordinal)
            .ThenBy(file => int.TryParse(file.Name[10..].TrimStart('-'), out int number) ? number : 0)
            .Select(file => file.Path);
    }

    internal static bool Matches(LogEntryResponse entry, string? job, LogLevel level) =>
        (string.IsNullOrEmpty(job) || entry.JobId == job)
        && (level == LogLevel.Info || Enum.TryParse(entry.Level, out LogLevel entryLevel) && entryLevel >= level && entryLevel != LogLevel.System);

    internal static string ReadText(string path, long from, out long end)
    {
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.Position = from;
        using MemoryStream content = new();
        file.CopyTo(content);
        byte[] bytes = content.ToArray();
        // Leave out a line that is still being written.
        int complete = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        end = from + complete;
        return Encoding.UTF8.GetString(bytes, 0, complete);
    }

    internal static List<LogEntryResponse> Parse(string path, string text)
    {
        List<LogEntryResponse> entries = [];
        if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path)[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime day)) return entries;
        foreach (string line in text.Split('\n'))
        {
            Match match = EntryPattern().Match(line.TrimEnd('\r'));
            if (match.Success)
                entries.Add(new LogEntryResponse(day + TimeSpan.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value,
                    match.Groups[3].Success ? match.Groups[3].Value : null, match.Groups[4].Value));
            // Lines before the first entry are the file's header, with the computer's name.
            else if (entries.Count > 0 && line.Length > 0 && !line.StartsWith("----------", StringComparison.Ordinal))
                entries[^1] = entries[^1] with { Text = entries[^1].Text + "\n" + line };
        }
        return entries;
    }
}

/// <summary>Reads new entries as they are written and continues in the next file after a rotation.</summary>
public sealed class LogFollower(string? job, LogLevel level)
{
    private string _path = "";
    private long _position;

    public List<LogEntryResponse> Start(int limit)
    {
        _path = Logger.CurrentFilePath ?? "";
        List<LogEntryResponse> entries = LogReader.ReadLast(job, level, limit);
        _position = _path.Length == 0 ? 0 : new FileInfo(_path).Length;
        return entries;
    }

    public List<LogEntryResponse> ReadNew()
    {
        List<LogEntryResponse> entries = [];
        string current = Logger.CurrentFilePath ?? "";
        if (current != _path)
        {
            Read(entries);
            _path = current;
            _position = 0;
        }
        Read(entries);
        return entries;
    }

    private void Read(List<LogEntryResponse> entries)
    {
        if (!File.Exists(_path) || new FileInfo(_path).Length <= _position) return;
        string text = LogReader.ReadText(_path, _position, out _position);
        entries.AddRange(LogReader.Parse(_path, text).Where(entry => LogReader.Matches(entry, job, level)));
    }
}

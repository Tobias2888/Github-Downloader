using System.Reflection;
using LoggerLib;
using Xunit;

namespace GithubDownloader.Tests;

// LoggerLib owns a global stream; isolate log-capture tests from other collections.
[Collection("Repository dragging")]
public sealed class LoggerTests : IAsyncLifetime
{
    private static readonly AsyncLocal<string?> Job = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghd-logger-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDirectory = Logger.LogDir;
    private readonly int _previousRetention = Logger.KeepLogs;

    public async Task InitializeAsync()
    {
        Logger.LogDir = _root;
        await Logger.CreateFileAsync();
    }

    [Fact]
    public async Task RotationUnderParallelWritesLosesNoLinesAndKeepsTheOpenFile()
    {
        Logger.MaxFileBytes = 4000;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(writer => Task.Run(async () =>
        {
            for (int line = 0; line < 100; line++) await Logger.LogI($"writer {writer} line {line} end");
        })));

        string[] files = Directory.GetFiles(_root);
        Assert.True(files.Length > 5);
        Assert.Contains(Logger.CurrentFilePath, files);
        Assert.All(files, file => Assert.True(new FileInfo(file).Length <= 4000));
        HashSet<string> written = Lines(files).Select(line => line[(line.IndexOf("--- ", StringComparison.Ordinal) + 4)..]).ToHashSet();
        for (int writer = 0; writer < 8; writer++)
            for (int line = 0; line < 100; line++) Assert.Contains($"writer {writer} line {line} end", written);
    }

    [Fact]
    public async Task RetentionNeverDeletesTheOpenFile()
    {
        Logger.KeepLogs = 2;
        Logger.MaxFileBytes = 2000;
        for (int line = 0; line < 200; line++) await Logger.LogI($"line {line}");

        Assert.Equal(2, Directory.GetFiles(_root).Length);
        Assert.Contains("line 199", await ReadAsync(Logger.CurrentFilePath!));
    }

    [Fact]
    public async Task StartsANewFileWithTheFirstLineOfANewDay()
    {
        Logger.RotateDaily = true;
        string first = Logger.CurrentFilePath!;
        await Logger.LogI("same day");
        Assert.Equal(first, Logger.CurrentFilePath);

        FieldInfo date = typeof(Logger).GetField("_fileDate", BindingFlags.NonPublic | BindingFlags.Static)!;
        date.SetValue(null, DateTime.Now.Date.AddDays(-1));
        await Logger.LogI("next day");
        Assert.NotEqual(first, Logger.CurrentFilePath);
        Assert.DoesNotContain("next day", await ReadAsync(first));
        Assert.Contains("next day", await ReadAsync(Logger.CurrentFilePath!));
    }

    [Fact]
    public async Task FailedRotationKeepsWritingToTheCurrentFile()
    {
        string file = Logger.CurrentFilePath!;
        string blocker = Path.Combine(_root, "not-a-directory");
        await File.WriteAllTextAsync(blocker, "");
        Logger.LogDir = blocker;
        Logger.MaxFileBytes = 1;
        await Logger.LogI("still here");
        Assert.Equal(file, Logger.CurrentFilePath);
        Assert.Contains("still here", await ReadAsync(file));
    }

    [Fact]
    public async Task LinesCarryThePrefixOfTheirOwnJobIncludingFirstChanceExceptions()
    {
        Logger.LinePrefix = () => Job.Value;
        Logger.LogFirstChance = true;
        async Task RunAsync(string id)
        {
            Job.Value = $"[job {id}]";
            for (int line = 0; line < 20; line++)
            {
                await Logger.LogI($"from {id}");
                await Task.Yield();
                try { throw new FormatException($"thrown in {id}"); }
                catch (FormatException) { }
            }
        }
        await Task.WhenAll(Task.Run(() => RunAsync("aaaa")), Task.Run(() => RunAsync("bbbb")));
        Logger.LogFirstChance = false;
        await Logger.LogI("outside");

        List<string> lines = Lines(Directory.GetFiles(_root)).ToList();
        foreach (string id in new[] { "aaaa", "bbbb" })
        {
            Assert.Equal(20, lines.Count(line => line.EndsWith($"[Info] --- [job {id}] from {id}", StringComparison.Ordinal)));
            Assert.Equal(20, lines.Count(line => line.Contains($"[job {id}] First chance: System.FormatException: thrown in {id}", StringComparison.Ordinal)));
        }
        Assert.Contains(lines, line => line.EndsWith("--- outside", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PrivateFilesAreOnlyReadableByTheirOwner()
    {
        if (OperatingSystem.IsWindows()) return;
        Logger.OwnerOnly = true;
        await Logger.CreateFileAsync();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Logger.CurrentFilePath!));
    }

    private static IEnumerable<string> Lines(IEnumerable<string> files) =>
        files.SelectMany(file => ReadAsync(file).GetAwaiter().GetResult().Split('\n')).Where(line => line.Contains("] --- ", StringComparison.Ordinal));

    private static async Task<string> ReadAsync(string path)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return await reader.ReadToEndAsync();
    }

    public async Task DisposeAsync()
    {
        Logger.LinePrefix = null;
        Logger.LogFirstChance = false;
        Logger.MaxFileBytes = 0;
        Logger.RotateDaily = false;
        Logger.OwnerOnly = false;
        Logger.KeepLogs = _previousRetention;
        Logger.LogDir = _previousDirectory;
        await Logger.CreateFileAsync();
        Directory.Delete(_root, recursive: true);
    }
}

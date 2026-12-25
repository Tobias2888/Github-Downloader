using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GithubDownloader.Cli.Args;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Diagnostics;
using Xunit;

namespace GithubDownloader.Tests;

[Collection("Crash reporting")]
public sealed class CrashReportingTests : IDisposable
{
    private const string Server = "https://crashes.example.org/v1/apps/NqjswMZrsEdAJS9U23aTGzgc59jv1FwC";
    private readonly string _settingsFile = Path.Join(FileManager.AppdataPath, "crash-reporting.json");

    public CrashReportingTests() => File.Delete(_settingsFile);

    public void Dispose() => File.Delete(_settingsFile);

    [Fact]
    public void ChoiceIsUnsetUntilChosen()
    {
        Assert.Null(CrashReporting.LoadLevel());

        CrashReporting.SetLevel(DiagnosticsLevel.Off);

        Assert.Equal(DiagnosticsLevel.Off, CrashReporting.LoadLevel());
        Assert.False(CrashReporting.IsEnabled);
    }

    [Fact]
    public void UnreadableSettingsCountAsNotChosen()
    {
        File.WriteAllText(_settingsFile, "{ not json");

        Assert.Null(CrashReporting.LoadLevel());
    }

    [Theory]
    [InlineData("{\"Enabled\": true}", DiagnosticsLevel.Crashes)]
    [InlineData("{\"Enabled\": false}", DiagnosticsLevel.Off)]
    public void ChoiceOfGlitchTipVersionsCarriesOver(string json, DiagnosticsLevel expected)
    {
        File.WriteAllText(_settingsFile, json);

        Assert.Equal(expected, CrashReporting.LoadLevel());
    }

    [Fact]
    public void SavesLevelServerAndKeepsInstallId()
    {
        CrashReporting.Save(DiagnosticsLevel.CrashesAndLogs, $"{Server}/crash");
        DiagnosticsSettings first = DiagnosticsSettings.Load();
        CrashReporting.SetLevel(DiagnosticsLevel.Crashes);
        DiagnosticsSettings second = DiagnosticsSettings.Load();

        Assert.Equal(Server, first.CustomServer);
        Assert.Equal(Server, second.Server);
        Assert.Equal(DiagnosticsLevel.Crashes, second.Level);
        Assert.Equal(first.InstallId, second.InstallId);

        CrashReporting.Save(DiagnosticsLevel.Off, null);
    }

    [Fact]
    public void TheInstallationIdIsOnlyShownOnceItStaysTheSame()
    {
        File.WriteAllText(_settingsFile, "{\"Enabled\": true}");
        Assert.Null(CrashReporting.SavedInstallId);

        CrashReporting.Save(DiagnosticsLevel.Off, null);
        string? id = CrashReporting.SavedInstallId;
        Assert.NotNull(id);
        Assert.Equal(id, CrashReporting.SavedInstallId);
        Assert.Equal(id, CrashReporting.Settings.InstallId);
        Assert.Equal(DiagnosticsSettings.Load(), CrashReporting.Settings);
    }

    [Fact]
    public void BuiltInServerIsUsedWithoutCustomServer()
    {
        DiagnosticsSettings settings = new(DiagnosticsLevel.Crashes, null, "id");

        Assert.Equal("https://crashdesk.tobias.hofinga.at/v1/apps/NqjswMZrsEdAJS9U23aTGzgc59jv1FwC", settings.Server);
    }

    [Theory]
    [InlineData(Server + "/crash", Server)]
    [InlineData(Server + "/logs", Server)]
    [InlineData(Server + "/", Server)]
    [InlineData("https://example.org/crashdesk/v1/apps/abcdefgh12/crash", "https://example.org/crashdesk/v1/apps/abcdefgh12")]
    [InlineData("http://localhost:8000/v1/apps/abcdefgh12/crash", "http://localhost:8000/v1/apps/abcdefgh12")]
    public void ReadsCrashdeskAddresses(string input, string expected)
    {
        Assert.True(DiagnosticsSettings.TryParseServer(input, out string? server, out string _));
        Assert.Equal(expected, server);
    }

    [Theory]
    [InlineData("http://crashes.example.org/v1/apps/abcdefgh12/crash")]
    [InlineData("https://crashes.example.org/")]
    [InlineData("https://crashes.example.org/v1/apps/short/crash")]
    [InlineData("https://crashes.example.org/v1/apps/abcdefgh12/crash?x=1")]
    [InlineData("not an address")]
    public void RefusesOtherAddresses(string input)
    {
        Assert.False(DiagnosticsSettings.TryParseServer(input, out string? _, out string error));
        Assert.NotEmpty(error);
        Assert.Throws<ArgumentException>(() => CrashReporting.Save(DiagnosticsLevel.Crashes, input));
    }

    [Fact]
    public void ReportHasExactlyCrashdeskFieldsWithoutHomeFolder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Exception exception = Thrown(() => throw new InvalidOperationException($"Could not open {home}/secret.txt"));

        CrashReport report = CrashReporting.CreateReport(exception, "desktop");
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(report, CrashReport.JsonOptions));

        Assert.Equal(["format", "id", "version", "system", "seconds", "reason", "message", "stack"],
            json.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(1, report.Format);
        Assert.Matches(@"^\d{1,3}\.\d{1,3}\.\d{1,3}$", report.Version);
        Assert.Equal("exception", report.Reason);
        Assert.Equal("System.InvalidOperationException: Could not open ~/secret.txt", report.Message);
        Assert.EndsWith(", desktop", report.System);
        Assert.DoesNotContain(Environment.MachineName, report.System);
        Assert.Contains(report.Stack, frame => frame.Contains("GithubDownloader"));
        Assert.All(report.Stack, frame => Assert.Matches(@"^[\w .+\-~:<>,*&()\[\]/@$]{1,300}$", frame));
        Assert.All(report.Stack, frame => Assert.DoesNotContain(home, frame));
    }

    [Fact]
    public void ReportPutsRootCauseFirstAndAlwaysHasAnAppFrame()
    {
        Exception inner = Thrown(() => throw new IOException("Disk full"));
        InvalidOperationException outer = new("Saving failed", inner);

        CrashReport report = CrashReporting.CreateReport(outer, "web");

        Assert.StartsWith("System.IO.IOException: Disk full (in System.InvalidOperationException)", report.Message);
        CrashReport unthrown = CrashReporting.CreateReport(new TimeoutException("never thrown"), "web");
        Assert.Equal("GithubDownloader.Diagnostics.CrashReporting (caught in the web app)", Assert.Single(unthrown.Stack));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, SendResult.Stored)]
    [InlineData(HttpStatusCode.UnprocessableEntity, SendResult.Refused)]
    [InlineData(HttpStatusCode.NotFound, SendResult.Refused)]
    [InlineData(HttpStatusCode.TooManyRequests, SendResult.Later)]
    [InlineData(HttpStatusCode.ServiceUnavailable, SendResult.Later)]
    public void KeepsOnlyWhatCanStillBeStored(HttpStatusCode status, SendResult expected)
    {
        Assert.Equal(expected, CrashdeskClient.Classify(status));
    }

    [Fact]
    public void CliDoesNotAskWhenRedirected()
    {
        StringWriter output = new();

        ArgCrashReports.AskForConsentIfNeeded(redirected: true, new StringReader("c\n"), output);

        Assert.Equal("", output.ToString());
        Assert.Null(CrashReporting.LoadLevel());
    }

    [Theory]
    [InlineData("\n", DiagnosticsLevel.Off)]
    [InlineData("c\n", DiagnosticsLevel.Crashes)]
    [InlineData("l\n", DiagnosticsLevel.CrashesAndLogs)]
    public void CliSavesAnswer(string answer, DiagnosticsLevel expected)
    {
        StringWriter output = new();

        ArgCrashReports.AskForConsentIfNeeded(redirected: false, new StringReader(answer), output);

        Assert.Contains("[N/c/l]", output.ToString());
        Assert.Equal(expected, CrashReporting.LoadLevel());
        CrashReporting.SetLevel(DiagnosticsLevel.Off);
    }

    [Fact]
    public void CliSetsLevelAndServer()
    {
        StringWriter output = new();
        StringWriter error = new();

        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports", "logs"], output, error));
        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports", "server", $"{Server}/crash"], output, error));
        Assert.Equal(DiagnosticsLevel.CrashesAndLogs, CrashReporting.LoadLevel());
        Assert.Equal(Server, DiagnosticsSettings.Load().CustomServer);
        Assert.Equal(2, ArgCrashReports.Execute(["crash-reports", "server", "http://example.org"], output, error));
        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports", "server", "default"], output, error));
        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports", "off"], output, error));
        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports"], output, error));
        Assert.Equal(2, ArgCrashReports.Execute(["crash-reports", "maybe"], output, error));

        Assert.Contains("Crash reports and logs are sent to your Crashdesk server", output.ToString());
        Assert.EndsWith($"Nothing is sent.{Environment.NewLine}Installation ID (logs carry it): {CrashReporting.SavedInstallId}{Environment.NewLine}"
            + $"Privacy notice: {CrashReporting.PrivacyNotice}{Environment.NewLine}", output.ToString());
        Assert.Null(DiagnosticsSettings.Load().CustomServer);
    }

    [Fact]
    public void LogLinesBecomeCrashdeskEntriesWithoutHeader()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        LogShipper shipper = LogShipper.ForTests(new DateOnly(2026, 12, 21));

        Assert.Null(shipper.Parse("Machine: my-computer"));
        LogShipper.LogEntry? entry = shipper.Parse($"[10:00:02] [Error] --- Could not open {home}/x");
        LogShipper.LogEntry? afterMidnight = shipper.Parse("[00:00:05] [Info] --- Still running");

        Assert.NotNull(entry);
        Assert.Equal("error", entry.Level);
        Assert.Equal("Could not open ~/x", entry.Message);
        Assert.Matches(new Regex("^2026-12-21T\\d{2}:00:02Z$"), entry.Time);
        Assert.NotNull(afterMidnight);
        // The log only has the time of day; a line after midnight belongs to the next day.
        Assert.True(DateTimeOffset.Parse(afterMidnight.Time) > DateTimeOffset.Parse(entry.Time));
    }

    [Fact]
    public void LogShippingContinuesInTheNextFileWithoutLosingLines()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ghd-shipper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string first = Path.Combine(folder, "2026-12-21.log");
            string second = Path.Combine(folder, "2026-12-22.log");
            File.WriteAllText(first, "Machine: my-computer\n[23:59:50] [Info] --- one\n");
            using LogShipper shipper = LogShipper.ForTests(new DateOnly(2026, 12, 21), first);
            shipper.Collect(first);
            File.AppendAllText(first, "[23:59:58] [Info] --- two\n");
            File.WriteAllText(second, "Machine: my-computer\n[00:00:01] [Info] --- three\n");
            shipper.Collect(second);

            Assert.Equal(["one", "two", "three"], shipper.WaitingEntries.Select(entry => entry.Message));
            DateTimeOffset[] times = shipper.WaitingEntries.Select(entry => DateTimeOffset.Parse(entry.Time)).ToArray();
            Assert.Equal(TimeSpan.FromSeconds(3), times[2] - times[1]);

            // The finished file may already be deleted by the log retention.
            File.Delete(second);
            File.WriteAllText(first, "[00:00:09] [Info] --- four\n");
            shipper.Collect(first);
            Assert.Equal("four", shipper.WaitingEntries[^1].Message);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void LogFileIsSentWithoutComputerNameAndHomeFolder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string file = $"----------\n\nMachine: my-computer\nOS: Arch Linux\n\n----------\n\n[10:00:00] [Info] --- Machine: not the header\n[10:00:01] [Error] --- Could not open {home}/x\n";

        string sent = System.Text.Encoding.UTF8.GetString(LogShipper.FileText(file));

        Assert.DoesNotContain("my-computer", sent);
        Assert.Contains("OS: Arch Linux", sent);
        Assert.Contains("[10:00:00] [Info] --- Machine: not the header", sent);
        Assert.Contains("Could not open ~/x", sent);
    }

    [Fact]
    public void LargeLogFileIsCutToItsLastTwoMegabytes()
    {
        string line = "[10:00:00] [Info] --- " + new string('x', 100) + "\n";
        string file = string.Concat(Enumerable.Repeat(line, 30_000)) + "[23:59:59] [Info] --- last line";

        byte[] sent = LogShipper.FileText(file);
        string text = System.Text.Encoding.UTF8.GetString(sent);

        Assert.True(sent.Length <= 2 * 1024 * 1024);
        Assert.StartsWith("[Earlier lines are left out", text);
        Assert.EndsWith("last line", text);
        Assert.StartsWith("[10:00:00]", text.Split('\n')[1]);
    }

    private static Exception Thrown(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            return exception;
        }
        throw new InvalidOperationException("Nothing was thrown");
    }
}

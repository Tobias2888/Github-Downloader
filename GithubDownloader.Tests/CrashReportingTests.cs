using GithubDownloader.Cli.Args;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Diagnostics;
using Sentry;
using Sentry.Protocol;
using Xunit;

namespace GithubDownloader.Tests;

[Collection("Crash reporting")]
public sealed class CrashReportingTests : IDisposable
{
    private readonly string _consentFile = Path.Join(FileManager.AppdataPath, "crash-reporting.json");

    public CrashReportingTests() => File.Delete(_consentFile);

    public void Dispose() => File.Delete(_consentFile);

    [Fact]
    public void ConsentIsUnsetUntilChosen()
    {
        Assert.Null(CrashReporting.LoadConsent());

        CrashReporting.SetConsent(false);

        Assert.False(CrashReporting.LoadConsent());
        Assert.False(CrashReporting.IsEnabled);
    }

    [Fact]
    public void UnreadableConsentCountsAsNotChosen()
    {
        File.WriteAllText(_consentFile, "{ not json");

        Assert.Null(CrashReporting.LoadConsent());
    }

    [Fact]
    public void ReportsDropMachineAndUserAndHomeFolder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        SentryEvent sentryEvent = new(new InvalidOperationException($"Could not open {home}/secret.txt"))
        {
            ServerName = "my-machine",
            User = new SentryUser { Username = "someone", Id = "id" }
        };
        sentryEvent.SentryExceptions = [new SentryException { Value = $"Could not open {home}/secret.txt" }];
        sentryEvent.Contexts.Device.Name = "my-machine";

        SentryEvent result = CrashReporting.Anonymize(sentryEvent);

        Assert.Null(result.ServerName);
        Assert.Null(result.User.Username);
        Assert.Null(result.User.Id);
        Assert.Null(result.Contexts.Device.Name);
        Assert.Equal("Could not open ~/secret.txt", Assert.Single(result.SentryExceptions!).Value);
        Assert.False(string.IsNullOrEmpty(result.Contexts.OperatingSystem.Name));
        Assert.Equal(Environment.ProcessorCount, result.Contexts.Device.ProcessorCount);
    }

    [Fact]
    public void CliDoesNotAskWhenRedirected()
    {
        StringWriter output = new();

        ArgCrashReports.AskForConsentIfNeeded(redirected: true, new StringReader("y\n"), output);

        Assert.Equal("", output.ToString());
        Assert.Null(CrashReporting.LoadConsent());
    }

    [Fact]
    public void CliSavesDeclinedAnswer()
    {
        StringWriter output = new();

        ArgCrashReports.AskForConsentIfNeeded(redirected: false, new StringReader("\n"), output);

        Assert.Contains("[y/N]", output.ToString());
        Assert.False(CrashReporting.LoadConsent());
    }

    [Fact]
    public void CliStatusReportsChoice()
    {
        StringWriter output = new();
        StringWriter error = new();

        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports", "off"], output, error));
        Assert.Equal(0, ArgCrashReports.Execute(["crash-reports"], output, error));
        Assert.Equal(2, ArgCrashReports.Execute(["crash-reports", "maybe"], output, error));

        Assert.Contains("are not sent.", output.ToString());
        Assert.False(CrashReporting.LoadConsent());
    }
}

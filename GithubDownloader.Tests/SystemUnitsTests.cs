using System.Diagnostics;
using GithubDownloader.Core;
using GithubDownloader.Core.Enums;
using GithubDownloader.Core.History;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Operations;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class SystemUnitsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ghd-units-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousDirectory = SystemUnits.ResultDirectory;

    public SystemUnitsTests()
    {
        Directory.CreateDirectory(_directory);
        SystemUnits.ResultDirectory = _directory;
    }

    private static ProcessStartInfo Command(params string[] arguments) => new("/usr/bin/sudo", arguments)
    {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
    };

    /// <summary>Uses the user's own service manager, which needs no administrator rights.</summary>
    private static bool UseUserManager()
    {
        if (!SystemUnits.Supported || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"))) return false;
        using Process process = Process.Start(new ProcessStartInfo("/usr/bin/systemctl", ["--user", "is-system-running"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        string state = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (state is not ("running" or "degraded")) return false;
        SystemUnits.UseUserManager = true;
        SystemUnits.Enabled = true;
        return true;
    }

    [Fact]
    public void AuthorizationStaysInFrontAndTheCommandIsUnchanged()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        ProcessStartInfo original = Command("-S", "-p", "", "/usr/bin/pacman", "-U", "--", "/tmp/a $HOME.pkg.tar.zst");
        original.RedirectStandardInput = true;
        ProcessStartInfo wrapped = SystemUnits.Wrap(original, "ghd-install-x");
        Assert.Equal("/usr/bin/sudo", wrapped.FileName);
        Assert.True(wrapped.RedirectStandardInput);
        Assert.Equal(["-S", "-p", "", "/usr/bin/systemd-run"], wrapped.ArgumentList.Take(4));
        Assert.Equal(["--", "/usr/bin/pacman", "-U", "--", "/tmp/a $$HOME.pkg.tar.zst"], wrapped.ArgumentList.TakeLast(5));
        Assert.DoesNotContain("--pipe", wrapped.ArgumentList);
    }

    [Fact]
    public async Task OutputAndExitCodeOfTheUnitReachTheCaller()
    {
        if (!UseUserManager()) return;
        List<string> lines = [];
        PackageInstaller installer = new(new InstallationContext(Platform.Terminal));
        int exitCode = await installer.RunPackageInstallCommandAsync(
            Command("/bin/sh", "-c", "echo \"$1\"; echo problem >&2; printf unfinished; exit 7", "sh", "größe $HOME"), lines.Add);
        Assert.Equal(7, exitCode);
        Assert.Equal(["größe $HOME", "problem", "unfinished"], lines);
        Assert.False(PendingInstallation.Exists);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task TheResultIsRecordedAfterTheCallerWasKilled(int exitCode)
    {
        if (!UseUserManager()) return;
        Repo repo = new() { Id = "r" + Guid.NewGuid().ToString("N")[..8], Url = "https://example.org/app", Name = "owner/app", CurrentInstallTag = "v1", Tag = "v2" };
        UpdateManager.Repos.Add(repo);
        string job = Guid.NewGuid().ToString("N")[..8];
        try
        {
            HistoryScope? history = null;
            string unit = SystemUnits.NewName();
            await Task.Run(() =>
            {
                JobScope.Enter(job, "web");
                history = OperationHistory.Store.Begin(HistoryAction.Update, repo);
                PendingInstallation.Save(unit, [new PendingPackage(repo.Id, "v2", "", "app")]);
            });
            using Process caller = Process.Start(SystemUnits.Wrap(Command("/bin/sh", "-c", $"echo start; sleep 1.5; echo end; exit {exitCode}"), unit))!;
            while (!File.Exists(SystemUnits.LogPath(unit))) await Task.Delay(20);
            caller.Kill();
            // What the next start does with an entry whose program is gone.
            history!.Finish(HistoryStatus.Interrupted, HistoryOutcome.Interrupted);
            Assert.False(File.Exists(SystemUnits.ExitPath(unit)));

            bool? succeeded = await PendingInstallation.RecoverAsync(_ => { }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(exitCode == 0, succeeded);
            Assert.Equal("start\nend\n", await File.ReadAllTextAsync(SystemUnits.LogPath(unit)));
            Assert.Equal(exitCode == 0 ? "v2" : "v1", repo.CurrentInstallTag);
            Assert.Equal(exitCode == 0 ? "app" : "", repo.InstalledArchPackage);
            HistoryEntry entry = OperationHistory.Store.Query(new(IncludeSteps: true)).Entries.Single(item => item.JobId == job);
            Assert.Equal(exitCode == 0 ? HistoryStatus.Succeeded : HistoryStatus.Failed, entry.Status);
            Assert.False(PendingInstallation.Exists);
        }
        finally { UpdateManager.Repos.Remove(repo); }
    }

    [Fact]
    public async Task AnUnknownResultIsNotTakenForSuccess()
    {
        if (!UseUserManager()) return;
        PendingInstallation.Save("ghd-install-never-started", [new PendingPackage("https://example.org/x", "v2", "", "app")]);
        Assert.Null(await PendingInstallation.RecoverAsync(_ => { }, CancellationToken.None));
        Assert.False(PendingInstallation.Exists);
    }

    public void Dispose()
    {
        SystemUnits.Enabled = false;
        SystemUnits.UseUserManager = false;
        SystemUnits.ResultDirectory = _previousDirectory;
        Directory.Delete(_directory, recursive: true);
    }
}

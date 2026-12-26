using System.Diagnostics;
using GithubDownloader.Cli;
using GithubDownloader.Cli.Args;
using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using Xunit;

namespace GithubDownloader.Tests;

/// <summary>The clients with real programs; Linux only, like the archives and signals they use.</summary>
public sealed class ClientTests
{
    private static Repo Repository(string name) => new()
    {
        Url = $"https://api.github.com/repos/{name}/releases/latest", Name = name, Tags = ["latest", "v1", "v2"]
    };

    private static DaemonClient Connect(DaemonProcess daemon) => new("cli", daemon.Socket);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        Stopwatch time = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(time.Elapsed < DaemonProcess.Limit, "Timed out: " + what);
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task CommandsThatStartTogetherShareOneDaemonAndDoNotWaitForItsEnd()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("owner/one"));
        (int ExitCode, string Output, string Error)[] results = await Task.WhenAll(
            daemon.RunCliAsync("list", "repos"), daemon.RunCliAsync("list", "versions", "0"), daemon.RunCliAsync("repo", "0"));
        Assert.All(results, result => Assert.True(result.ExitCode == 0, result.Error));
        Assert.Contains("owner/one", results[0].Output);
        Assert.Contains("v2", results[1].Output);
        Assert.Contains("Name: owner/one", results[2].Output);
        Assert.Single(daemon.LogText().Split('\n'), line => line.Contains("] --- Daemon ") && line.Contains(" started ("));

        (int statusCode, string status, string _) = await daemon.RunCliAsync("daemon", "status");
        Assert.Equal(0, statusCode);
        Assert.Contains("user mode", status);
        Assert.Contains("Web UI: off (port 2008, this computer only)", status);
        Assert.False(Directory.GetFiles(Path.Combine(daemon.Data, "logs")).Any());
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(daemon.Data, "logs", "cli")));
    }

    [Fact]
    public async Task AFailedCheckIsNotReportedAsSuccess()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess(Repository("owner/one")) { Offline = true }.StartAsync();
        foreach (string[] args in new[] { new[] { "check" }, ["check", "0"], ["update", "--all"], ["update", "0"] })
        {
            (int code, string _, string error) = await daemon.RunCliAsync(args);
            Assert.True(code == 4, $"{string.Join(' ', args)} returned {code}: {error}");
            Assert.Contains("Failed to check releases for owner/one", error);
        }
    }

    [Fact]
    public async Task ACheckOfNothingSucceeds()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess { Offline = true }.StartAsync();
        Assert.Equal(0, (await daemon.RunCliAsync("check")).ExitCode);
        Assert.Equal(0, (await daemon.RunCliAsync("update", "--all")).ExitCode);
    }

    [Fact]
    public async Task RepositoryCommandsChangeTheDaemonsState()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess(Repository("owner/one"), Repository("owner/two")).StartAsync();
        using DaemonClient client = Connect(daemon);
        (int, string, string)[] results =
        [
            await daemon.RunCliAsync("repo", "1", "set-channel", "prerelease"),
            await daemon.RunCliAsync("repo", "1", "set-version", "v1"),
            await daemon.RunCliAsync("repo", "1", "set-asset-rule", "*linux*")
        ];
        Assert.All(results, result => Assert.True(result.Item1 == 0, result.Item3));
        GithubDownloader.Core.Contracts.RepoResponse repo = (await client.GetRepositoriesAsync())[1];
        Assert.True(repo.IncludePrereleases);
        Assert.Equal("v1", repo.TargetTag);
        Assert.Equal("*linux*", repo.AssetRule);

        Assert.Equal(3, (await daemon.RunCliAsync("remove", "2")).ExitCode);
        Assert.Equal(0, (await daemon.RunCliAsync("remove", "0")).ExitCode);
        Assert.Equal("owner/two", Assert.Single(await client.GetRepositoriesAsync()).Name);

        (int portCode, string port, string portError) = await daemon.RunCliAsync("daemon", "port", "2345");
        Assert.True(portCode == 0, portError);
        Assert.Contains("port 2345", port);
        Assert.Equal(2, (await daemon.RunCliAsync("daemon", "port", "70000")).ExitCode);
        Assert.Equal(2, (await daemon.RunCliAsync("daemon", "web", "maybe")).ExitCode);
        (int crashCode, string _, string crashError) = await daemon.RunCliAsync("crash-reports", "off");
        Assert.True(crashCode == 0, crashError);
        Assert.Equal("off", (await client.GetStatusAsync()).CrashReports);
    }

    [Fact]
    public async Task LocalInstallReportsProgressResultAndTheReasonOfAFailure()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        string archive = daemon.CreateArchive("example.zip");
        (int code, string output, string error) = await daemon.RunCliAsync("install-local", archive, "--extract-to", Path.Combine(daemon.Root, "app"));
        Assert.True(code == 0, output + error);
        Assert.EndsWith("Local file installed.\n", output);
        Assert.True(File.Exists(Path.Combine(daemon.Root, "app", "alpha")));

        string broken = Path.Combine(daemon.Root, "broken.zip");
        await File.WriteAllTextAsync(broken, "not a zip file");
        (int failed, string failedOutput, string reason) = await daemon.RunCliAsync("install-local", broken);
        Assert.Equal(1, failed);
        Assert.Contains("Local file installation failed.", failedOutput);
        Assert.NotEmpty(reason.Trim());

        (int logCode, string log, string _) = await daemon.RunCliAsync("daemon", "logs", "--level", "error");
        Assert.Equal(0, logCode);
        Assert.Contains("[job ", log);
    }

    [Fact]
    public async Task CtrlCCancelsTheWaitingJobOfTheCommand()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        using DaemonClient desktop = new("desktop", daemon.Socket);
        desktop.EnableAnswers();
        using CancellationTokenSource stop = new();
        // Waits for an answer, so the job of the command line has to wait too.
        Task<JobResponse> first = desktop.RunJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: daemon.CreateArchive("first.zip")), _ => { }, stop.Token);
        await WaitUntilAsync(async () => (await desktop.GetJobsAsync()).Any(job => job.WaitingForInput), "question");

        // A test run in the background ignores Ctrl+C and programs inherit that, so "env" turns it on again.
        using Process process = daemon.StartProgram(new ProcessStartInfo("env", ["--default-signal=INT", "dotnet",
            Path.Combine(AppContext.BaseDirectory, "ghd.dll"), "install-local", daemon.CreateArchive("second.zip")]));
        Assert.Equal("Waiting for another operation to finish...", await process.StandardOutput.ReadLineAsync().WaitAsync(DaemonProcess.Limit));
        using (Process kill = Process.Start("kill", ["-INT", process.Id.ToString()])) await kill.WaitForExitAsync();
        await process.WaitForExitAsync().WaitAsync(DaemonProcess.Limit);
        Assert.Equal(1, process.ExitCode);
        Assert.Contains("Cancelled.", await process.StandardOutput.ReadToEndAsync());

        List<JobResponse> jobs = await desktop.GetJobsAsync();
        Assert.Equal([JobStates.Running, JobStates.Cancelled], jobs.Select(job => job.State));
        await stop.CancelAsync();
        Assert.Equal(JobStates.Cancelled, (await first.WaitAsync(DaemonProcess.Limit)).State);
    }

    [Fact]
    public async Task TheConnectionStartsTheDaemonAgainAfterACrash()
    {
        if (!OperatingSystem.IsLinux()) return;
        using DaemonClient client = new("desktop", DaemonClient.DefaultSocketPath);
        System.Threading.Channels.Channel<SnapshotEvent> snapshots = System.Threading.Channels.Channel.CreateUnbounded<SnapshotEvent>();
        async Task OnEvent(ServerEvent item)
        {
            if (item.Name == EventNames.Snapshot) await snapshots.Writer.WriteAsync(item.Read<SnapshotEvent>());
        }

        await using (DaemonConnection connection = new(client, OnEvent, _ => Task.CompletedTask))
        {
            connection.Start();
            SnapshotEvent first = await snapshots.Reader.ReadAsync().AsTask().WaitAsync(DaemonProcess.Limit);
            using (Process process = Process.GetProcessById(first.Status.ProcessId)) process.Kill();
            SnapshotEvent second = await snapshots.Reader.ReadAsync().AsTask().WaitAsync(DaemonProcess.Limit);
            Assert.NotEqual(first.Status.ProcessId, second.Status.ProcessId);
        }
        await client.StopDaemonAsync();
        await WaitUntilAsync(async () => await DaemonLauncher.TryConnectAsync(client) is null, "stop");
    }

    [Fact]
    public async Task ServerModeNeverStartsASecondDaemon()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess) return;
        ServerMode.Override = true;
        try
        {
            Assert.Equal("/run/github-downloader/daemon.sock", DaemonClient.DefaultSocketPath);
            using DaemonClient client = new("desktop", DaemonClient.DefaultSocketPath);
            ServerModeException exception = await Assert.ThrowsAsync<ServerModeException>(() => DaemonLauncher.EnsureRunningAsync(client));
            Assert.Contains("sudo ghd daemon mode user", exception.Message);
        }
        finally { ServerMode.Override = null; }
    }

    [Fact]
    public async Task SwitchingToServerModeStopsUserDaemonsAndTurnsTheWebUiOn()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess user = await new DaemonProcess().StartAsync();
        await using DaemonProcess server = new();
        using System.Net.Sockets.TcpListener probe = new(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await File.WriteAllTextAsync(Path.Combine(server.Data, "daemon.json"), $"{{\"webEnabled\":false,\"port\":{port},\"access\":\"local\"}}");
        await server.StartAsync();
        string units = Path.Combine(server.Root, "units");
        Directory.CreateDirectory(units);
        await File.WriteAllTextAsync(Path.Combine(units, ServerMode.ServerUnit), "");

        List<string> calls = [];
        using StringWriter output = new();
        using StringWriter error = new();
        ModeSwitch Switch(bool root, Func<string[], Task<int>>? systemctl = null) => new(output, error)
        {
            IsRoot = root, HasSystemd = true, ServerSocket = server.Socket, UserSockets = () => [user.Socket], UnitFolders = [units],
            Systemctl = systemctl ?? (arguments =>
            {
                calls.Add(string.Join(' ', arguments));
                return Task.FromResult(0);
            })
        };

        Assert.Equal(1, await Switch(root: false).RunAsync(server: true));
        Assert.Contains("sudo", error.ToString());
        Assert.Empty(calls);

        // A running operation is not interrupted.
        using (DaemonClient client = new("desktop", user.Socket))
        {
            client.EnableAnswers();
            using CancellationTokenSource stop = new();
            Task<JobResponse> job = client.RunJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: user.CreateArchive("app.zip")), _ => { }, stop.Token);
            await WaitUntilAsync(async () => (await client.GetJobsAsync()).Any(item => item.WaitingForInput), "question");
            Assert.Equal(1, await Switch(root: true).RunAsync(server: true));
            Assert.Contains("An operation is running", error.ToString());
            Assert.Empty(calls);
            await stop.CancelAsync();
            await job.WaitAsync(DaemonProcess.Limit);
        }

        Assert.Equal(0, await Switch(root: true).RunAsync(server: true));
        Assert.Equal(["enable " + ServerMode.ServerUnit, "--global disable " + ServerMode.UserUnit, "start " + ServerMode.ServerUnit], calls);
        await user.Process.WaitForExitAsync().WaitAsync(DaemonProcess.Limit);
        using (DaemonClient client = Connect(server))
        {
            WebAccessResponse web = (await client.GetStatusAsync()).Web;
            Assert.True(web.Enabled);
            Assert.Equal("network", web.Access);
        }
        Assert.Contains($":{port}", output.ToString());
        Assert.Contains(ArgDaemon.NetworkWarning, output.ToString());

        calls.Clear();
        Assert.Equal(0, await Switch(root: true).RunAsync(server: false));
        Assert.Equal(["disable --now " + ServerMode.ServerUnit, "--global enable " + ServerMode.UserUnit], calls);

        // A failure leaves the computer as it was.
        calls.Clear();
        Assert.Equal(1, await Switch(root: true, arguments =>
        {
            calls.Add(string.Join(' ', arguments));
            return Task.FromResult(arguments[0] == "start" ? 1 : 0);
        }).RunAsync(server: true));
        Assert.Equal(["disable --now " + ServerMode.ServerUnit, "--global enable " + ServerMode.UserUnit], calls.TakeLast(2));
    }

    [Theory]
    [InlineData("3.8.2", "3.8.3", true)]
    [InlineData("3.8.3", "3.8.3", false)]
    [InlineData("3.10.0", "3.9.0", false)]
    [InlineData("3.8.3-beta", "3.9.0", true)]
    [InlineData("unknown", "3.9.0", false)]
    public void OnlyAnOlderDaemonIsReplaced(string running, string own, bool older) => Assert.Equal(older, DaemonLauncher.IsOlder(running, own));

    [Fact]
    public void AppImageDaemonIsCopiedOncePerVersion()
    {
        string root = Path.Combine(Path.GetTempPath(), "ghd-copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source = Path.Combine(root, "source");
            string target = Path.Combine(root, "target");
            Directory.CreateDirectory(source);
            string program = Path.Combine(source, "ghd-daemon");
            File.WriteAllText(program, "one");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            string first = DaemonLauncher.CopyOutOfAppImage(source, target, "1.0.0");
            Assert.Equal("one", File.ReadAllText(Path.Combine(first, "ghd-daemon")));
            if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(Path.Combine(first, "ghd-daemon")).HasFlag(UnixFileMode.UserExecute));
            File.WriteAllText(program, "two");
            string second = DaemonLauncher.CopyOutOfAppImage(source, target, "1.1.0");
            Assert.Equal("two", File.ReadAllText(Path.Combine(second, "ghd-daemon")));
            Assert.Equal([second], Directory.GetDirectories(target));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

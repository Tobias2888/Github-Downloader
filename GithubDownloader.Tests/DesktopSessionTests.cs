using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Desktop;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.Services;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Desktop.Views;
using Xunit;

namespace GithubDownloader.Tests;

/// <summary>The desktop app next to another client of the same daemon; Linux only, like the archives they install.</summary>
[Collection("Repository dragging")]
public sealed class DesktopSessionTests(RepositoryDragApplication application)
{
    private static Repo Repository(string name) => new()
    {
        Url = $"https://api.github.com/repos/{name}/releases/latest", Name = name, Tags = ["latest", "v1", "v2"], Tag = "v2",
        AssetNames = ["a.zip", "b.zip"], DownloadUrls = ["https://example.invalid/a", "https://example.invalid/b"]
    };

    private async Task RunAsync(DaemonProcess daemon, Func<App, DaemonSession, DaemonClient, Task> test)
    {
        await daemon.StartAsync();
        await application.Dispatch(async () =>
        {
            await using DaemonSession session = await daemon.ConnectDesktopAsync();
            using DaemonClient other = new("cli", daemon.Socket);
            await test((App)Application.Current!, session, other);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TheWindowSaysThatTheServiceIsStartingUntilItsStateArrives()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("owner/a"));
        await daemon.StartAsync();
        await application.Dispatch(async () =>
        {
            App app = (App)Application.Current!;
            await using DaemonSession session = app.Session;
            MainWindow window = new() { DataContext = app.MainViewModel };
            window.Show();
            Border banner = window.FindControl<Border>("Connecting")!;
            Assert.False(banner.IsVisible);

            session.Connect(new DaemonClient("desktop", daemon.Socket));
            Assert.True(banner.IsVisible);
            Assert.Empty(session.Repos);

            await session.Ready.WaitAsync(DaemonProcess.Limit);
            Assert.Null(session.Problem);
            Assert.False(banner.IsVisible);
            Assert.Single(session.Repos);
            window.Hide();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RepositoriesFollowOtherClientsWithoutReplacingTheShownObjects()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("owner/a"), Repository("owner/b"), Repository("owner/c"));
        await RunAsync(daemon, async (app, session, other) =>
        {
            Repo[] shown = session.Repos.ToArray();
            Assert.Equal(new[] { "owner/a", "owner/b", "owner/c" }, shown.Select(repo => repo.Name));
            await other.ReorderRepositoriesAsync([shown[2].Url, shown[0].Url, shown[1].Url]);
            await DesktopConnection.UntilAsync(() => session.Repos[0] == shown[2], "the new order");
            Assert.Equal(new[] { shown[2], shown[0], shown[1] }, session.Repos);

            await other.UpdateRepositoryAsync(shown[0].Url, new UpdateRepoRequest(NewFileName: "renamed"));
            await DesktopConnection.UntilAsync(() => shown[0].NewFileName == "renamed", "the new name");

            // The open page of a repository closes when another client removes it.
            app.RepoDetailsViewModel.Repo = shown[1];
            app.MainViewModel.SwitchPage(ViewNames.RepoDetails);
            await other.RemoveRepositoryAsync(shown[1].Url);
            await DesktopConnection.UntilAsync(() => session.Repos.Count == 2, "the removal");
            Assert.IsNotType<RepoDetailsViewModel>(app.MainViewModel.CurrentPage);

            session.Repos.Move(0, 1);
            await DesktopConnection.UntilAsync(() => daemon.ReadRepositories()[0].Url == shown[0].Url, "the order of this app is saved");
            Assert.Equal(new[] { shown[0], shown[2] }, session.Repos);
        });
    }

    [Fact]
    public async Task EditsAreSavedPerFieldAndAreNotRevertedByOtherChanges()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("owner/a"));
        await RunAsync(daemon, async (_, session, other) =>
        {
            Repo repo = session.Repos[0];
            repo.DownloadPath = "/typed";
            await other.UpdateRepositoryAsync(repo.Url, new UpdateRepoRequest(NewFileName: "theirs", DownloadPath: "/theirs"));
            await DesktopConnection.UntilAsync(() => repo.NewFileName == "theirs", "the other field");
            Assert.Equal("/typed", repo.DownloadPath);
            await DesktopConnection.UntilAsync(() => daemon.ReadRepositories()[0].DownloadPath == "/typed", "the edit saves itself");
            Assert.Equal("theirs", daemon.ReadRepositories()[0].NewFileName);

            repo.DownloadAssetIndex = 1;
            repo.ExcludedFromDownloadAll = true;
            await session.SaveChangesAsync();
            Assert.Equal(1, daemon.ReadRepositories()[0].DownloadAssetIndex);
            Assert.True(daemon.ReadRepositories()[0].ExcludedFromDownloadAll);

            // Selecting a version drops the old files, whose selection must not be sent.
            List<string> problems = [];
            session.SaveFailed += problems.Add;
            repo.TargetTag = "v1";
            await session.SaveChangesAsync();
            Assert.Equal("v1", daemon.ReadRepositories()[0].TargetTag);
            Assert.Empty(problems);
        });
    }

    [Fact]
    public async Task AnEditThatCannotBeSavedIsUndoneAndReported()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("owner/a"));
        await RunAsync(daemon, async (app, session, other) =>
        {
            Repo repo = session.Repos[0];
            List<string> problems = [];
            session.SaveFailed += problems.Add;
            repo.DownloadPath = "/kept";
            await session.SaveChangesAsync();
            Environment.SetEnvironmentVariable("GITHUB_DOWNLOADER_DAEMON", "/nonexistent/ghd-daemon");
            try
            {
                daemon.Process.Kill();
                await DesktopConnection.UntilAsync(() => session.Problem is not null, "the loss is noticed");
                Assert.False(app.MainViewModel.IsConnecting);
                Assert.Equal(session.Problem, app.MainViewModel.ConnectionProblem);
                repo.DownloadPath = "/lost";
                await session.SaveChangesAsync();
                Assert.Contains("owner/a", Assert.Single(problems));
                Assert.Equal("/kept", repo.DownloadPath);
                Assert.NotNull(app.MainViewModel.Notice);
                Assert.False(await app.RunJobAsync(new StartJobRequest(JobKinds.Search)));
                Assert.False(app.DownloadStatusViewModel.IsUpdating);
            }
            finally { Environment.SetEnvironmentVariable("GITHUB_DOWNLOADER_DAEMON", null); }
        });
    }

    [Fact]
    public async Task AJobOfAnotherClientIsShownWithoutAPopupAndCanBeCancelled()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new();
        string archive = daemon.CreateArchive("tool.zip");
        await RunAsync(daemon, async (app, session, other) =>
        {
            app.MainWindow = new MainWindow();
            app.MainWindow.Show();
            app.SelectExecutable = (_, _) => throw new InvalidOperationException("Only the client that started the job is asked.");
            other.EnableAnswers();
            JobResponse job = await other.StartJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: archive));
            await DesktopConnection.UntilAsync(() => session.Jobs.Any(item => item.Id == job.Id && item.WaitingForInput), "the job appears");
            Assert.True(app.DownloadStatusViewModel.IsUpdating);
            Assert.Equal(job.Title, app.DownloadStatusViewModel.Title);
            Assert.Contains("terminal", app.DownloadStatusViewModel.ProgressText);
            Assert.NotEmpty(app.DownloadStatusViewModel.Logs);
            Assert.Empty(app.MainWindow.OwnedWindows);

            app.DownloadStatusViewModel.Cancel();
            await DesktopConnection.UntilAsync(() => !app.DownloadStatusViewModel.IsUpdating, "the job ends");
            Assert.Equal(JobStates.Cancelled, (await other.GetJobAsync(job.Id)).State);
            app.MainWindow.Close();
        });
    }

    [Fact]
    public async Task OwnJobAsksForTheProgramShowsItsWindowAndClosesItAfterSuccess()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new();
        string archive = daemon.CreateArchive("tool.zip");
        await RunAsync(daemon, async (app, session, _) =>
        {
            app.MainWindow = new MainWindow();
            app.MainWindow.Show();
            int windows = 0;
            app.SelectExecutable = (_, choices) =>
            {
                windows = app.MainWindow.OwnedWindows.OfType<DownloadStatus>().Count();
                return Task.FromResult<string?>(choices.Single(choice => choice.EndsWith("beta", StringComparison.Ordinal)));
            };
            Assert.True(await app.RunJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: archive)));
            Assert.Equal(1, windows);
            Assert.Empty(app.MainWindow.OwnedWindows);
            await DesktopConnection.UntilAsync(() => session.LocalApps.Count == 1, "the app appears");
            Assert.EndsWith("beta", session.LocalApps[0].ExecutablePath);

            // A failed job stays open and leads to its log.
            string broken = Path.Combine(daemon.Root, "broken.zip");
            File.WriteAllText(broken, "no archive");
            Assert.False(await app.RunJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: broken)));
            DownloadStatus status = Assert.Single(app.MainWindow.OwnedWindows.OfType<DownloadStatus>());
            Assert.True(status.FindControl<Button>("BtnOpenLog")!.IsVisible);
            Assert.Contains(session.Jobs[^1].Id, status.FindControl<TextBlock>("FailureText")!.Text);
            status.Close();

            // Refused before a job was created.
            Assert.False(await app.RunJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: Path.Combine(daemon.Root, "missing.zip"))));
            Assert.Contains("does not exist", app.MainViewModel.Notice);
            Assert.Empty(app.MainWindow.OwnedWindows);
            app.MainWindow.Close();
        });
    }

    [Fact]
    public async Task LogWindowFollowsTheDaemonAndFiltersByJob()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new();
        string archive = daemon.CreateArchive("tool.zip");
        await RunAsync(daemon, async (app, session, _) =>
        {
            DaemonLogsWindow log = new(session, null);
            log.Show();
            await DesktopConnection.UntilAsync(() => log.Lines.Count > 0, "the log appears");
            app.SelectExecutable = (_, choices) => Task.FromResult<string?>(choices[0]);
            Assert.True(await app.RunJobAsync(new StartJobRequest(JobKinds.InstallLocal, Path: archive)));
            string id = session.Jobs[^1].Id;
            await DesktopConnection.UntilAsync(() => log.Lines.Any(line => line.Text.Contains($"[{id}]")), "the job's lines follow");
            log.FindControl<TextBox>("JobId")!.Text = id;
            await DesktopConnection.UntilAsync(() => log.Lines.Count > 0 && log.Lines.All(line => line.Text.Contains($"[{id}]")), "only the job's lines");
            log.Close();
        });
    }

    [Fact]
    public async Task WebAccessIsTurnedOnInTheSettingsAndNetworkAccessNeedsConfirmation()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new();
        await RunAsync(daemon, async (_, session, other) =>
        {
            SettingsView view = new();
            Window window = new() { Content = view, Width = 1120, Height = 750 };
            window.Show();
            Assert.True(view.FindControl<Border>("WebAccess")!.IsVisible);
            ToggleSwitch web = view.FindControl<ToggleSwitch>("TglWebAccess")!;
            Assert.False(web.IsChecked);
            int port = DaemonTests.FreePort();
            view.FindControl<NumericUpDown>("WebPort")!.Value = port;
            view.FindControl<Button>("SaveWebPort")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DesktopConnection.UntilAsync(() => session.Status!.Web.Port == port, "the port is saved");
            web.IsChecked = true;
            await DesktopConnection.UntilAsync(() => session.Status!.Web is { Enabled: true, Addresses.Count: > 0 }, "the web UI is on");
            Assert.Contains(port.ToString(), view.FindControl<SelectableTextBlock>("WebAddresses")!.Text);

            ComboBox access = view.FindControl<ComboBox>("WebAccessSelector")!;
            access.SelectedIndex = 1;
            Assert.True(view.FindControl<Border>("NetworkAccessConfirmation")!.IsVisible);
            Assert.Equal("local", (await other.GetStatusAsync()).Web.Access);
            view.FindControl<Button>("CancelNetworkAccess")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, access.SelectedIndex);

            // A port that is in use is refused.
            using (System.Net.Sockets.TcpListener taken = new(System.Net.IPAddress.Loopback, 0))
            {
                taken.Start();
                view.FindControl<NumericUpDown>("WebPort")!.Value = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port;
                view.FindControl<Button>("SaveWebPort")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await DesktopConnection.UntilAsync(() => view.FindControl<TextBlock>("WebStatus")!.IsVisible, "the refusal is shown");
                Assert.Equal(port, session.Status!.Web.Port);
            }

            // Another client's change shows up in the open page.
            await other.UpdateWebAsync(new UpdateWebAccessRequest(Enabled: false));
            await DesktopConnection.UntilAsync(() => web.IsChecked == false, "the web UI is off again");
            window.Close();
        });
    }
}

using DesktopProgram = GithubDownloader.Desktop.Program;
using GithubDownloader.Desktop;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GithubDownloader.Desktop.Services;
using GithubDownloader.Desktop.Views;
using GithubDownloader.Core.Models;
using Xunit;

namespace GithubDownloader.Tests;

[Collection("Repository dragging")]
public sealed class DesktopStartupTests
{
    private readonly RepositoryDragApplication _application;

    public DesktopStartupTests(RepositoryDragApplication application) => _application = application;

    [Fact]
    public async Task StartupAttachesTheConfiguredTrayIconToTheApplication()
    {
        await _application.Dispatch(() =>
        {
            App app = Assert.IsAssignableFrom<App>(Application.Current);
            TrayIcons? previousIcons = TrayIcon.GetIcons(app);
            try
            {
                app.InitializeTrayIcon();

                TrayIcon icon = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.True(icon.IsVisible);
                Assert.NotNull(icon.Icon);
                Assert.Equal("Github Downloader", icon.ToolTipText);
                Assert.Collection(icon.Menu!.Items,
                    item => Assert.Equal("Quit", Assert.IsType<NativeMenuItem>(item).Header));
            }
            finally
            {
                TrayIcon.SetIcons(app, previousIcons);
            }

            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("--gui")]
    [InlineData("--hidden")]
    public async Task WindowOpensWithTheRepositoriesOnceTheDaemonSentThem(string? argument)
    {
        await _application.Dispatch(async () =>
        {
            App app = Assert.IsAssignableFrom<App>(Application.Current);
            TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
            string[] args = argument is null ? [] : [argument];
            bool showWindow = DesktopProgram.ShouldShowWindow(args);
            using DesktopActivationService activation = new(NewInstanceName(), showWindow);
            Task startup = app.InitializeAsync(activation, connected.Task);
            Assert.Null(app.MainWindow);
            app.Session.Repos.Add(new Repo { Name = "cached/repository", Url = "https://api.github.com/repos/cached/repository" });
            connected.SetResult();
            await startup.WaitAsync(TimeSpan.FromSeconds(1));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(showWindow, app.MainWindow?.IsVisible ?? false);

            Assert.True(await activation.ActivateAsync(TimeSpan.FromSeconds(5)));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(app.MainWindow!.IsVisible);
            Assert.NotNull(app.MainWindow.Icon);
            app.MainWindow.UpdateLayout();
            HomeView home = Assert.Single(app.MainWindow.GetVisualDescendants().OfType<HomeView>());
            Assert.Same(app.Session.Repos, home.FindControl<ItemsControl>("RepoList")!.ItemsSource);
            app.MainWindow.Hide();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task WindowOpensWithoutTheDaemonAndSaysWhatIsWrong()
    {
        await _application.Dispatch(async () =>
        {
            App app = Assert.IsAssignableFrom<App>(Application.Current);
            using DesktopActivationService activation = new(NewInstanceName());
            await app.InitializeAsync(activation, new TaskCompletionSource().Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(app.MainWindow!.IsVisible);

            app.MainWindow.UpdateLayout();
            Border banner = app.MainWindow.FindControl<Border>("ConnectionProblem")!;
            Assert.False(banner.IsVisible);
            app.MainViewModel.ConnectionProblem = "The service did not start.";
            app.MainViewModel.IsServerMode = true;
            Assert.True(banner.IsVisible);
            Assert.True(app.MainWindow.FindControl<Button>("OpenWebUi")!.IsVisible);
            app.MainViewModel.ConnectionProblem = null;
            Assert.False(banner.IsVisible);
            app.MainWindow.Hide();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RepositoryRowOffersToOpenTheAppOnceItsLauncherIsFound()
    {
        if (!OperatingSystem.IsLinux()) return;
        string id = "ghd-row-test-" + Guid.NewGuid().ToString("N");
        string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        DirectoryInfo data = Directory.CreateTempSubdirectory("ghd-row-test-");
        try
        {
            string applications = Directory.CreateDirectory(Path.Combine(data.FullName, "applications")).FullName;
            File.WriteAllText(Path.Combine(applications, id + ".desktop"), "[Desktop Entry]\nType=Application\nName=Test\nExec=/bin/sh\n");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", data.FullName);
            await _application.Dispatch(async () =>
            {
                Assert.True(await OffersToOpenAsync(new Repo { Id = "row-test-with", Name = "with/launcher", Url = "https://api.github.com/repos/with/launcher", InstalledAppImageId = id }, expected: true));
                Assert.False(await OffersToOpenAsync(new Repo { Id = "row-test-without", Name = "without/launcher", Url = "https://api.github.com/repos/without/launcher", InstalledAppImageId = id + "-missing" }, expected: false));
            }, CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", dataHome);
            data.Delete(recursive: true);
        }
    }

    private static async Task<bool> OffersToOpenAsync(Repo repo, bool expected)
    {
        RepoEntryControl row = new() { DataContext = repo };
        Window window = new() { Content = row };
        window.Show();
        Button open = row.FindControl<Button>("BtnOpen")!;
        Button logs = row.FindControl<Button>("BtnLogs")!;
        for (int attempt = 0; attempt < (expected ? 250 : 15) && !open.IsEnabled; attempt++) await Task.Delay(20);
        Assert.True(open.IsVisible);
        Assert.Equal(open.IsEnabled, logs.IsVisible);
        bool offered = open.IsEnabled;
        window.Close();
        return offered;
    }

    private static string NewInstanceName() => "ghd-startup-test-" + Guid.NewGuid().ToString("N");
}

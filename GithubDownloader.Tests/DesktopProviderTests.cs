using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ColorTextBlock.Avalonia;
using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
using GithubDownloader.Desktop;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.Models;
using GithubDownloader.Desktop.Services;
using GithubDownloader.Desktop.Views;
using Xunit;

namespace GithubDownloader.Tests;

/// <summary>Several platforms and skipped versions in the desktop app. Those that need a daemon run on Linux only.</summary>
[Collection("Repository dragging")]
public sealed class DesktopProviderTests(RepositoryDragApplication application)
{
    private static Repo Repository(string id, string name = "owner/a", string installed = "v1") => new()
    {
        Id = id, Url = "https://api.github.com/repos/owner/a/releases/latest", Name = name, Tags = ["latest", "v1", "v2"], Tag = "v2",
        CurrentInstallTag = installed, AutoExtract = true, AssetNames = ["a.zip"], DownloadUrls = ["https://example.invalid/a"]
    };

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Theory]
    [InlineData(ProviderKind.GitHub, "https://host/a/b/issues/12")]
    [InlineData(ProviderKind.Gitea, "https://host/a/b/issues/12")]
    [InlineData(ProviderKind.Forgejo, "https://host/a/b/issues/12")]
    [InlineData(ProviderKind.GitLab, "https://host/a/b/-/issues/12 https://host/a/b/-/merge_requests/34")]
    public async Task IssueNumbersLinkToThePagesOfThePlatform(ProviderKind provider, string expected)
    {
        await application.Dispatch(() =>
        {
            List<string> opened = [];
            CHyperlink own = new([new CRun { Text = "own" }]) { CommandParameter = "https://elsewhere/" };
            CInline[] content = GitHubIssueLinker.Linkify([new CRun { Text = "Fixes #12 and !34, not a#5 or b!6" }, own], "https://host/a/b", provider, opened.Add).ToArray();
            CHyperlink[] links = content.OfType<CHyperlink>().ToArray();
            Assert.Equal(expected, string.Join(' ', links[..^1].Select(link => link.CommandParameter)));
            // The changelog's own links are checked before they are opened, too.
            foreach (CHyperlink link in links) link.Command!(link.CommandParameter!);
            Assert.Equal("https://elsewhere/", opened[^1]);
            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData("https://gitlab.com/group/project", true)]
    [InlineData("http://git.example.org/a/b", true)]
    [InlineData("file:///usr/bin/true", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("/usr/bin/true", false)]
    [InlineData("--help", false)]
    [InlineData("", false)]
    public void OnlyWebAddressesAreOpened(string url, bool expected) => Assert.Equal(expected, RepoDetailsView.TryGetWebAddress(url, out _));

    [Fact]
    public async Task SkippedVersionsAreNoUpdatesAndEntriesWithTheSameNameCountSeparately()
    {
        List<string> messages = [];
        NotificationService service = new(() => new NotificationSettings(), message =>
        {
            messages.Add(message);
            return Task.FromResult(true);
        });
        Repo first = Repository("r00000001");
        first.SkippedTags = ["v2"];
        Assert.False(App.HasAvailableUpdates([first]));
        await service.NotifyUpdatesAvailableAsync([first]);
        Assert.Empty(messages);

        Repo second = Repository("r00000002");
        await service.NotifyUpdatesAvailableAsync([first, second]);
        first.SkippedTags = [];
        await service.NotifyUpdatesAvailableAsync([first, second]);
        Assert.Equal(new[] { "1 update is available", "2 updates are available" }, messages);
    }

    [Fact]
    public async Task ASkippedOfferDoesNotLookLikeAnUpdateInTheList()
    {
        await application.Dispatch(() =>
        {
            Repo repo = Repository("r00000001");
            RepoEntryControl entry = new() { DataContext = repo };
            Window window = new() { Width = 1100, Height = 200, Content = entry };
            window.Show();
            window.UpdateLayout();
            Button update = entry.FindControl<Button>("BtnUpdate")!;
            bool ShowsArrow() => entry.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "→" && text.IsEffectivelyVisible);
            Assert.True(update.IsEnabled && ShowsArrow());
            repo.SkippedTags = ["v2"];
            Assert.False(update.IsEnabled || ShowsArrow());
            window.Close();
            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task EntriesWithTheSameAddressAreToldApartByTheirId()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("r00000001"), Repository("r00000002")) { Offline = true };
        await daemon.StartAsync();
        await application.Dispatch(async () =>
        {
            await using DaemonSession session = await daemon.ConnectDesktopAsync();
            Assert.Equal(new[] { "r00000001", "r00000002" }, session.Repos.Select(repo => repo.Id));
            session.Repos[1].NewFileName = "second";
            await session.SaveChangesAsync();
            Assert.Equal(new[] { "", "second" }, daemon.ReadRepositories().Select(repo => repo.NewFileName));
            await session.Client.RemoveRepositoryAsync("r00000001");
            await DesktopConnection.UntilAsync(() => session.Repos.Count == 1, "the removal");
            Assert.Equal("r00000002", session.Repos[0].Id);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SkippingInTheDetailsIsSavedListedAndOnlyInstalledAfterConfirmation()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new(Repository("r00000001")) { Offline = true };
        await daemon.StartAsync();
        await application.Dispatch(async () =>
        {
            App app = (App)Application.Current!;
            await using DaemonSession session = await daemon.ConnectDesktopAsync();
            Repo repo = session.Repos[0];
            app.RepoDetailsViewModel.Repo = repo;
            app.MainViewModel.SwitchPage(ViewNames.RepoDetails);
            MainWindow window = app.MainWindow = new MainWindow { DataContext = app.MainViewModel };
            window.Show();
            window.UpdateLayout();
            RepoDetailsView details = Assert.Single(window.GetVisualDescendants().OfType<RepoDetailsView>());
            Button skip = details.FindControl<Button>("BtnSkip")!;
            StackPanel list = details.FindControl<StackPanel>("StpSkippedVersions")!;
            TextBlock notice = details.FindControl<TextBlock>("TbxSkippedOffer")!;
            await DesktopConnection.UntilAsync(() => skip.Content as string == "Skip v2", "the page is loaded");
            Assert.True(skip.IsVisible);
            Assert.False(list.IsVisible || notice.IsVisible);

            Click(skip);
            await DesktopConnection.UntilAsync(() => repo.SkippedTags.Contains("v2"), "the version is skipped");
            window.UpdateLayout();
            Assert.Equal(new[] { "v2" }, daemon.ReadRepositories()[0].SkippedTags);
            Assert.False(skip.IsVisible);
            Assert.True(list.IsVisible && notice.IsVisible);
            Assert.Contains("v2 is marked as skipped", notice.Text);
            Assert.Contains("Installed: v1", details.FindControl<TextBlock>("TbxSkippedHint")!.Text);

            // Refusing the question starts nothing.
            await DesktopConnection.UntilAsync(() => session.Jobs.Count > 0 && session.Jobs.All(job => !DaemonSession.IsOpen(job)), "the daemon's own check ends");
            Click(details.FindControl<Button>("BtnUpdate")!);
            ConfirmDialog question = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            Assert.Contains("v2 is marked as skipped. Install it anyway?", question.Title);
            Click(question.FindControl<Button>("CancelButton")!);
            await Task.Delay(100);
            Assert.DoesNotContain(session.Jobs, job => job.Kind == JobKinds.Update);

            // The download then fails, because there is no network; without the permission the daemon would refuse.
            Click(details.FindControl<Button>("BtnUpdate")!);
            Click(Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>()).FindControl<Button>("ConfirmButton")!);
            await DesktopConnection.UntilAsync(() => session.Jobs.Any(job => job.Kind == JobKinds.Update && !DaemonSession.IsOpen(job)), "the update ends");
            Assert.DoesNotContain("marked as skipped", session.Jobs.Last(job => job.Kind == JobKinds.Update).Error);

            Click(list.GetVisualDescendants().OfType<Button>().Single());
            await DesktopConnection.UntilAsync(() => repo.SkippedTags.Count == 0, "the version is allowed again");
            Assert.Empty(daemon.ReadRepositories()[0].SkippedTags);
            Assert.True(skip.IsVisible);
            foreach (Window owned in window.OwnedWindows.ToArray()) owned.Close();
            window.Close();
            app.MainWindow = null;
            app.MainViewModel.SwitchPage(ViewNames.Home);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ServersWithATokenAreListedAndTheTokenBoxIsMasked()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using DaemonProcess daemon = new() { Offline = true };
        File.WriteAllText(Path.Combine(daemon.Data, "token-servers.json"), "[{\"Kind\":\"GitLab\",\"BaseUrl\":\"https://git.example.org\"}]");
        await daemon.StartAsync();
        await application.Dispatch(async () =>
        {
            await using DaemonSession session = await daemon.ConnectDesktopAsync();
            HomeView home = new();
            Window window = new() { Width = 1120, Height = 750, Content = home };
            window.Show();
            ItemsControl saved = home.FindControl<ItemsControl>("SavedTokens")!;
            await DesktopConnection.UntilAsync(() => saved.ItemCount > 0, "the servers are listed");
            Assert.Equal("GitLab (git.example.org)", Assert.IsType<ProviderInstance>(Assert.Single(saved.Items)).DisplayName);
            Assert.NotEqual(default, home.FindControl<TextBox>("TbxPat")!.PasswordChar);
            ComboBox platform = home.FindControl<ComboBox>("CobTokenPlatform")!;
            Assert.False(platform.IsVisible);
            home.FindControl<TextBox>("TbxTokenServer")!.Text = "git.example.org";
            Assert.True(platform.IsVisible);
            Assert.Equal(0, platform.SelectedIndex);
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TheScrollBarDoesNotCoverTheFormAndEveryPlatformCanBeUsedByName()
    {
        if (!OperatingSystem.IsLinux()) return;
        using FakeForge server = new();
        server.AddGitea("owner/app", "[]", forgejo: true);
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        await application.Dispatch(async () =>
        {
            await using DaemonSession session = await daemon.ConnectDesktopAsync();
            HomeView home = new();
            Window window = new() { Width = 1400, Height = 600, Content = home };
            window.Show();
            TextBox owner = home.FindControl<TextBox>("TbxOwner")!;
            ScrollViewer scroll = owner.FindAncestorOfType<ScrollViewer>()!;
            ScrollBar bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(item => item.TemplatedParent == scroll && item.Orientation == Avalonia.Layout.Orientation.Vertical);
            Assert.True(bar.Bounds.Width > 0);
            double left = bar.TranslatePoint(default, scroll)!.Value.X;
            foreach (string name in new[] { "TbxUrl", "TbxOwner", "TbxRepo", "TbxServer", "CobPlatform", "TbxPat" })
            {
                Control control = home.FindControl<Control>(name)!;
                Assert.True(control.TranslatePoint(new Point(control.Bounds.Width, 0), scroll)!.Value.X <= left, name);
            }
            owner.Text = "owner";
            home.FindControl<TextBox>("TbxRepo")!.Text = "app";
            home.FindControl<TextBox>("TbxServer")!.Text = server.Url;
            Button add = home.FindControl<Button>("BtnAddRepo")!;
            Click(add);
            await DesktopConnection.UntilAsync(() => session.Repos.Count == 1, "the repository is added");
            // The event can arrive before the answer to the request, which must not be cut off by the end of the test.
            await DesktopConnection.UntilAsync(() => add.IsEnabled, "the request is answered");
            Assert.Equal(ProviderKind.Forgejo, session.Repos[0].Provider);
            window.Close();
        }, CancellationToken.None);
    }
}

using GithubDownloader.Core.Repositories;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Desktop;
using System.Collections.ObjectModel;
using System.Reflection;
using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Desktop.Services;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GithubDownloader.Desktop.Models;
using GithubDownloader.Desktop.Views;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;
using Xunit;

namespace GithubDownloader.Tests;

[Collection("Repository dragging")]
public sealed class SettingsViewTests
{
    private readonly RepositoryDragApplication _application;
    public SettingsViewTests(RepositoryDragApplication application) => _application = application;

    [Theory]
    [InlineData(2, 1, true)]
    [InlineData(2, 0, true)]
    [InlineData(null, 2, true)]
    [InlineData(2, 3, false)]
    [InlineData(2, 2, false)]
    [InlineData(2, null, false)]
    [InlineData(null, null, false)]
    public async Task RetentionWarningAppearsOnlyForLowerLimitsAndDraftChangesInvalidateConfirmation(int? saved, int? proposed, bool warning)
    {
        await _application.Dispatch(() =>
        {
            App app = (App)Application.Current!;
            AppSettings previous = app.MainViewModel.AppSettings;
            try
            {
                app.MainViewModel.AppSettings = new() { Shared = new() { LocalInstallerVersionsToKeep = saved } };
                SettingsView view = new();
                SettingsViewModel model = Assert.IsType<SettingsViewModel>(view.DataContext);
                model.LocalInstallerRetentionMode = proposed.HasValue ? 0 : 1;
                if (proposed.HasValue) model.LocalInstallerVersionsToKeep = proposed.Value;
                Assert.Equal(warning, view.FindControl<TextBlock>("LocalInstallerRetentionWarning")!.IsVisible);
                if (warning)
                {
                    model.SaveLocalInstallerRetention();
                    Assert.True(model.ShowLocalInstallerRetentionConfirmation);
                    model.LocalInstallerVersionsToKeep++;
                    Assert.False(model.ShowLocalInstallerRetentionConfirmation);
                    model.ConfirmLocalInstallerRetention();
                    Assert.Equal(saved, app.MainViewModel.AppSettings.Shared.LocalInstallerVersionsToKeep);
                }
            }
            finally { app.MainViewModel.AppSettings = previous; }
            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(0, InstallerExportMode.None)]
    [InlineData(1, InstallerExportMode.Newest)]
    [InlineData(2, InstallerExportMode.All)]
    public async Task ExportDialogReturnsSelectedModeAndAllowsCancellation(int index, InstallerExportMode expected)
    {
        await _application.Dispatch(async () =>
        {
            Window owner = new();
            owner.Show();
            try
            {
                ExportConfigurationDialog dialog = new();
                Task<InstallerExportMode?> result = dialog.ShowDialog<InstallerExportMode?>(owner);
                ComboBox modes = dialog.FindControl<ComboBox>("InstallerMode")!;
                Assert.Equal(3, modes.ItemCount);
                Assert.Equal(0, modes.SelectedIndex);
                modes.SelectedIndex = index;
                dialog.FindControl<Button>("ConfirmExport")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(expected, await result);

                dialog = new();
                result = dialog.ShowDialog<InstallerExportMode?>(owner);
                dialog.FindControl<Button>("CancelExport")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(await result);
            }
            finally { owner.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public void OldSettingsKeepPlatformDefaultAndCustomRulesRoundTrip()
    {
        SharedSettings settings = JsonSerializer.Deserialize<SharedSettings>("{}")!;
        Assert.Equal(AssetSelection.GetDefaultRule(), settings.DefaultAssetRule);
        Assert.Equal(2, settings.LocalInstallerVersionsToKeep);
        settings.DefaultAssetRule = "*{linux,Linux}*\n! *arm64*";
        SharedSettings restored = JsonSerializer.Deserialize<SharedSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(settings.DefaultAssetRule, restored.DefaultAssetRule);
        settings.DefaultAssetRule = "";
        restored = JsonSerializer.Deserialize<SharedSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Empty(restored.DefaultAssetRule);
    }

    [Fact]
    public async Task LocalInstallerLimitSavesZeroAndUnlimitedAndPrunesOnlyAfterApply()
    {
        await using DaemonProcess daemon = new();
        LocalAppStore apps = new(Path.Combine(daemon.Data, "local-apps.json"));
        List<LocalInstallerVersion> versions = [];
        for (int version = 1; version <= 3; version++)
        {
            string installer = Path.Combine(daemon.Data, "local-installers", $"app-v{version}.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(installer)!);
            File.WriteAllText(installer, "saved installer");
            versions.Add(new(installer, DateTimeOffset.UtcNow.AddMinutes(version)));
        }
        apps.Save(new()
        {
            Id = "example", FileName = "app-v3.zip", InstallationName = "local/example",
            Kind = LocalAppKind.Archive, InstallerPath = versions[2].Path, InstallerVersions = versions
        });
        await daemon.StartAsync();
        await _application.Dispatch(async () =>
        {
            await using DaemonSession session = await daemon.ConnectDesktopAsync();
            SettingsView view = new();
            Window window = new() { Content = view, Width = 1120, Height = 750 };
            window.Show();
            ComboBox mode = view.FindControl<ComboBox>("LocalInstallerRetentionModeSelector")!;
            NumericUpDown limit = view.FindControl<NumericUpDown>("LocalInstallerVersionLimit")!;
            Button save = view.FindControl<Button>("SaveLocalInstallerRetention")!;
            TextBlock status = view.FindControl<TextBlock>("LocalInstallerRetentionStatus")!;
            async Task ApplyAsync(Button button)
            {
                status.Text = "";
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await DesktopConnection.UntilAsync(() => status.Text!.Contains("Saved"), "the limit was applied");
            }

            Assert.Equal(0, mode.SelectedIndex);
            Assert.True(limit.IsEffectivelyEnabled);
            Assert.Equal(2m, limit.Value);
            Assert.All(versions, version => Assert.True(File.Exists(version.Path)));
            await ApplyAsync(save);
            Assert.Equal(2, daemon.ReadSettings().LocalInstallerVersionsToKeep);
            Assert.Equal(2, Assert.Single(apps.Read()).InstallerVersions.Count);
            Assert.False(File.Exists(versions[0].Path));
            Assert.Equal(2m, new SettingsView().FindControl<NumericUpDown>("LocalInstallerVersionLimit")!.Value);

            mode.SelectedIndex = 1;
            await ApplyAsync(save);
            Assert.Null(daemon.ReadSettings().LocalInstallerVersionsToKeep);
            Assert.Equal(2, Assert.Single(apps.Read()).InstallerVersions.Count);
            mode.SelectedIndex = 0;
            limit.Value = 0;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(view.FindControl<TextBlock>("LocalInstallerRetentionWarning")!.IsVisible);
            Assert.True(view.FindControl<Border>("LocalInstallerRetentionConfirmation")!.IsVisible);
            Assert.Null(daemon.ReadSettings().LocalInstallerVersionsToKeep);
            view.FindControl<Button>("CancelLocalInstallerRetention")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(view.FindControl<Border>("LocalInstallerRetentionConfirmation")!.IsVisible);
            Assert.Equal(2, Assert.Single(apps.Read()).InstallerVersions.Count);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ApplyAsync(view.FindControl<Button>("ConfirmLocalInstallerRetention")!);
            Assert.Equal(0, daemon.ReadSettings().LocalInstallerVersionsToKeep);
            LocalApp remaining = Assert.Single(apps.Read());
            Assert.True(remaining.IsInstalled);
            Assert.False(remaining.CanReinstall);
            Assert.Empty(remaining.InstallerVersions);
            Assert.All(versions, version => Assert.False(File.Exists(version.Path)));
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SharedSettingsAreSavedByTheDaemonAndFollowOtherClients()
    {
        await using DaemonProcess daemon = await new DaemonProcess().StartAsync();
        int previousRetention = LoggerLib.Logger.KeepLogs;
        try
        {
            await _application.Dispatch(async () =>
            {
                await using DaemonSession session = await daemon.ConnectDesktopAsync();
                SettingsView view = new();
                Window window = new() { Content = view, Width = 1120, Height = 750 };
                window.Show();
                TextBox rule = view.FindControl<TextBox>("TbxDefaultAssetRule")!;
                ToggleSwitch limit = view.FindControl<ToggleSwitch>("TglLimitSavedLogs")!;
                NumericUpDown count = view.FindControl<NumericUpDown>("SavedLogLimit")!;
                Assert.Equal(AssetSelection.GetDefaultRule(), rule.Text);
                Assert.NotNull(view.FindControl<Button>("OpenLogsFolderButton")!.Command);
                Assert.True(limit.IsChecked);
                Assert.Equal(30m, count.Value);
                limit.IsChecked = false;
                Assert.False(count.IsEffectivelyEnabled);
                limit.IsChecked = true;
                count.Value = 7;
                rule.Text = "*.zip\n! *arm64*";
                Assert.Equal(7, LoggerLib.Logger.KeepLogs);
                await session.SaveChangesAsync();
                Assert.Equal(7, daemon.ReadSettings().LogsToKeep);
                Assert.Equal(rule.Text, daemon.ReadSettings().DefaultAssetRule);
                Assert.Equal(rule.Text, new SettingsView().FindControl<TextBox>("TbxDefaultAssetRule")!.Text);

                // An empty rule means choosing by hand and must not turn into the default.
                rule.Text = "";
                await DesktopConnection.UntilAsync(() => daemon.ReadSettings().DefaultAssetRule == "", "the edit saved itself");

                // An edit that is not saved yet stays, everything else follows the other client.
                rule.Text = "mine";
                using DaemonClient other = new("cli", daemon.Socket);
                await other.UpdateSettingsAsync(new UpdateSharedSettingsRequest(LogsToKeep: 12, DefaultAssetRule: "theirs"));
                await DesktopConnection.UntilAsync(() => count.Value == 12m, "the other client's change appeared");
                Assert.Equal("mine", rule.Text);
                Assert.Equal(12, LoggerLib.Logger.KeepLogs);
                await session.SaveChangesAsync();
                Assert.Equal("mine", daemon.ReadSettings().DefaultAssetRule);
                Assert.Equal(12, daemon.ReadSettings().LogsToKeep);
                window.Close();
            }, CancellationToken.None);
        }
        finally { LoggerLib.Logger.KeepLogs = previousRetention; }
    }

    [Fact]
    public async Task NotificationEditorsPersistModeIntervalAndKdeProgress()
    {
        await _application.Dispatch(() =>
        {
            App app = (App)Application.Current!;
            AppSettings previousSettings = app.MainViewModel.AppSettings;
            FieldInfo settingsPath = typeof(AppSettings).GetField("_appSettingsFilePath", BindingFlags.NonPublic | BindingFlags.Static)!;
            string previousPath = (string)settingsPath.GetValue(null)!;
            string previousSharedPath = SharedSettings.FilePath;
            string temporaryPath = Path.Combine(Path.GetTempPath(), $"notification-settings-{Guid.NewGuid()}.json");
            try
            {
                settingsPath.SetValue(null, temporaryPath);
                SharedSettings.FilePath = temporaryPath + ".shared";
                app.MainViewModel.AppSettings = new();
                SettingsView view = new();
                ToggleSwitch kdeProgress = view.FindControl<ToggleSwitch>("TglKdeProgress")!;
                Assert.True(kdeProgress.IsChecked);
                kdeProgress.IsChecked = false;
                Assert.False(AppSettings.Load().Notifications.KdeProgress);
                Assert.True(AppSettings.Load().Notifications.DownloadsCompleted);
                Assert.True(AppSettings.Load().Notifications.UpdatesAvailable);
                ComboBox mode = view.FindControl<ComboBox>("UpdateNotificationModeSelector")!;
                NumericUpDown interval = view.FindControl<NumericUpDown>("UpdateReminderInterval")!;
                Assert.Equal(0, mode.SelectedIndex);
                Assert.False(interval.IsEffectivelyEnabled);
                mode.SelectedIndex = 1;
                interval.Value = 30;
                Assert.True(interval.IsEffectivelyEnabled);
                Assert.True(AppSettings.Load().Notifications.RepeatUpdateNotifications);
                Assert.Equal(30, AppSettings.Load().Notifications.UpdateReminderIntervalMinutes);
                SettingsView restored = new();
                Assert.False(restored.FindControl<ToggleSwitch>("TglKdeProgress")!.IsChecked);
                Assert.Equal(1, restored.FindControl<ComboBox>("UpdateNotificationModeSelector")!.SelectedIndex);
                Assert.Equal(30m, restored.FindControl<NumericUpDown>("UpdateReminderInterval")!.Value);
                mode.SelectedIndex = 0;
                Assert.False(AppSettings.Load().Notifications.RepeatUpdateNotifications);
                Assert.False(interval.IsEffectivelyEnabled);
            }
            finally
            {
                app.MainViewModel.AppSettings = previousSettings;
                settingsPath.SetValue(null, previousPath);
                SharedSettings.FilePath = previousSharedPath;
                File.Delete(temporaryPath);
                File.Delete(temporaryPath + ".shared");
            }
            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ReinstallAllRequiresConfirmationAndIncludesExcludedRepositories()
    {
        await _application.Dispatch(() =>
        {
            ObservableCollection<Repo> repos = ((App)Application.Current!).Session.Repos;
            Repo excluded = new() { Url = "https://github.com/owner/excluded", Name = "owner/excluded", ExcludedFromDownloadAll = true };
            repos.Add(new Repo { Url = "https://github.com/owner/included", Name = "owner/included" });
            repos.Add(excluded);
            SettingsView view = new();
            Border confirmation = view.FindControl<Border>("ReinstallConfirmation")!;
            Button reinstall = view.FindControl<Button>("ReinstallAll")!;
            Button confirm = view.FindControl<Button>("ConfirmReinstall")!;
            Assert.False(confirmation.IsVisible);

            reinstall.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(confirmation.IsVisible);
            Assert.Equal("Re-download and reinstall all 2 repositories?",
                view.FindControl<TextBlock>("ReinstallQuestion")!.Text);
            Assert.True(confirm.IsEnabled);

            view.FindControl<Button>("CancelReinstall")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(confirmation.IsVisible);
            Assert.True(excluded.ExcludedFromDownloadAll);
            Assert.Equal(2, repos.Count);

            repos.Clear();
            reinstall.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("No repositories to reinstall.", view.FindControl<TextBlock>("ReinstallQuestion")!.Text);
            Assert.False(confirm.IsEnabled);
            return Task.CompletedTask;
        }, CancellationToken.None);
    }
}

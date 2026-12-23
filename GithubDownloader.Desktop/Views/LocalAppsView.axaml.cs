using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Installation.Archives;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Platform.Storage;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GithubDownloader.Core.Models;
using GithubDownloader.Desktop.Services;

namespace GithubDownloader.Desktop.Views;

public partial class LocalAppsView : UserControl
{
    public event EventHandler<RoutedEventArgs>? InstallRequested;
    private bool _addingVersion;

    private readonly DaemonSession _session;

    public LocalAppsView()
    {
        InitializeComponent();
        _session = ((App)Application.Current!).Session;
        AttachedToVisualTree += (_, _) =>
        {
            _session.LocalAppsChanged += Refresh;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => _session.LocalAppsChanged -= Refresh;
    }

    private void Refresh()
    {
        AppsList.ItemsSource = _session.LocalApps;
        ListStatus.Text = _session.LocalApps.Count == 0 ? "No local apps installed yet." : "";
    }

    private static Task RunJobAsync(StartJobRequest request) => ((App)Application.Current!).RunJobAsync(request);

    private void Install_OnClick(object? sender, RoutedEventArgs e) => InstallRequested?.Invoke(this, e);

    private async void Settings_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LocalApp app } || TopLevel.GetTopLevel(this) is not Window owner) return;
        await new LocalAppSettingsDialog(app).ShowDialog(owner);
    }

    private async void Reinstall_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LocalApp app }) return;
        await RunJobAsync(new StartJobRequest(JobKinds.ReinstallLocal, LocalAppId: app.Id));
    }

    private async void AddVersion_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_addingVersion || sender is not Button { DataContext: LocalApp app }
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        _addingVersion = true;
        try
        {
            IReadOnlyList<IStorageFile> files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Add a version of {app.Name}",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Archives")
                {
                    Patterns = ArchiveExtractor.SupportedExtensions
                        .SelectMany(extension => new[] { "*" + extension, "*" + extension.ToUpperInvariant() }).ToArray()
                }]
            });
            if (files.Count == 0) return;
            string path = files[0].TryGetLocalPath() ?? throw new IOException("Choose an archive stored on this computer.");
            string? destination = null;
            if (!OperatingSystem.IsLinux() && string.IsNullOrWhiteSpace(app.ExtractionDirectory))
            {
                IReadOnlyList<IStorageFolder> folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = $"Extract {Path.GetFileName(path)} to", AllowMultiple = false
                });
                if (folders.Count == 0) return;
                destination = folders[0].TryGetLocalPath() ?? throw new IOException("Choose a folder on this computer.");
            }
            await RunJobAsync(new StartJobRequest(JobKinds.AddLocalVersion, LocalAppId: app.Id, Path: path, ExtractionDirectory: destination));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ListStatus.Text = $"Could not add the archive version: {exception.Message}";
        }
        finally { _addingVersion = false; }
    }

    private async void Uninstall_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LocalApp app } || TopLevel.GetTopLevel(this) is not Window owner) return;
        UninstallRepoDialog dialog = new(app);
        string? package = await dialog.ShowDialog<string?>(owner);
        if (package is null) return;
        await RunJobAsync(new StartJobRequest(JobKinds.UninstallLocal, LocalAppId: app.Id, PackageName: package));
    }

    private async void InstallVersion_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LocalApp app } || TopLevel.GetTopLevel(this) is not Window owner) return;
        LocalInstallerVersionDialog dialog = new(app);
        LocalInstallerVersion? version = await dialog.ShowDialog<LocalInstallerVersion?>(owner);
        if (version is null) return;
        await RunJobAsync(new StartJobRequest(JobKinds.InstallLocalVersion, LocalAppId: app.Id, Path: version.Path));
    }

    private void SystemUninstaller_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
            ListStatus.Text = "Uninstall the app in system settings. Its GHD entry and saved installer are kept for reinstalling.";
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ListStatus.Text = "Open your system's installed-apps settings to uninstall this app.";
        }
    }

    private async void Remove_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LocalApp app } || TopLevel.GetTopLevel(this) is not Window owner) return;
        UninstallRepoDialog dialog = new(app, removeOnly: true);
        if (await dialog.ShowDialog<string?>(owner) is null) return;
        try { await _session.Client.RemoveLocalAppAsync(app.Id); }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            ListStatus.Text = $"The entry could not be removed: {exception.Message}";
        }
    }
}

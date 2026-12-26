using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core.Configuration;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Desktop.Services;
using GithubDownloader.Core.Contracts;
using LoggerLib;

namespace GithubDownloader.Desktop.Views;

public partial class HomeView : UserControl
{
    private bool _installingLocalFiles;

    private async void InstallLocal_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_installingLocalFiles || TopLevel.GetTopLevel(this) is not TopLevel topLevel) return;
        string[] paths;
        _installingLocalFiles = true;
        try
        {
            IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Install local files",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Installers and archives")
                {
                    Patterns = LocalFileInstaller.SupportedExtensions
                        .SelectMany(extension => new[] { "*" + extension, "*" + extension.ToUpperInvariant() })
                        .Append("*.AppImage").Distinct().ToArray()
                }]
            });
            if (files.Count == 0) return;
            paths = files.Select(file => file.TryGetLocalPath()
                ?? throw new IOException("Choose files stored on this computer."))
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
            if (paths.Any(path => !LocalFileInstaller.SupportedExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))))
                throw new ArgumentException("Choose supported installers or archives.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await ShowLocalFileErrorAsync();
            return;
        }
        finally
        {
            _installingLocalFiles = false;
        }
        await InstallLocalFilesAsync(paths);
    }

    private Task ShowLocalFileErrorAsync() =>
        ShowToastAsync("Could not open the local files. Choose supported installers or archives stored on this computer.");

    private void LocalFiles_OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        bool accepted = !_installingLocalFiles && (e.DragEffects & DragDropEffects.Copy) != 0
            && TryGetLocalInstallPaths(e.DataTransfer, out _);
        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        LocalFileDropOverlay.IsVisible = accepted;
        e.Handled = true;
    }

    private void LocalFiles_OnDragLeave(object? sender, DragEventArgs e)
    {
        LocalFileDropOverlay.IsVisible = false;
    }

    private async void LocalFiles_OnDrop(object? sender, DragEventArgs e)
    {
        LocalFileDropOverlay.IsVisible = false;
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        string[] paths = [];
        bool accepted = !_installingLocalFiles && (e.DragEffects & DragDropEffects.Copy) != 0
            && TryGetLocalInstallPaths(e.DataTransfer, out paths);
        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (!accepted) return;
        await InstallLocalFilesAsync(paths);
    }

    internal static bool TryGetLocalInstallPaths(IDataTransfer data, out string[] paths)
    {
        paths = [];
        IStorageItem[] items = data.TryGetFiles()?.ToArray() ?? [];
        if (items.Length == 0) return false;
        List<string> localPaths = [];
        foreach (IStorageItem item in items)
        {
            string? path = item.TryGetLocalPath();
            if (item is not IStorageFile || path is null
                || !LocalFileInstaller.SupportedExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                return false;
            localPaths.Add(path);
        }
        paths = localPaths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        return true;
    }

    internal async Task InstallLocalFilesAsync(IReadOnlyList<string> paths)
    {
        if (_installingLocalFiles || paths.Count == 0) return;
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        _installingLocalFiles = true;
        try
        {
            List<(string Path, string? Destination)> installations = [];
            foreach (string path in paths)
            {
                if (!File.Exists(path)) throw new FileNotFoundException("The local file no longer exists.");
                string? destination = null;
                if (ArchiveExtractor.IsSupportedArchive(path) && !OperatingSystem.IsLinux())
                {
                    IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {
                        Title = $"Extract {Path.GetFileName(path)} to",
                        AllowMultiple = false
                    });
                    if (folders.Count == 0) return;
                    destination = folders[0].TryGetLocalPath();
                    if (destination is null) throw new IOException("Choose a folder on this computer.");
                }
                installations.Add((path, destination));
            }

            // One job each, all requested at once, so that nothing else gets in between.
            App application = (App)Application.Current!;
            await Task.WhenAll(installations.Select(installation => application.RunJobAsync(
                new StartJobRequest(JobKinds.InstallLocal, Path: installation.Path, ExtractionDirectory: installation.Destination))));
            AppTabs.SelectedIndex = 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await ShowLocalFileErrorAsync();
        }
        finally
        {
            _installingLocalFiles = false;
        }
    }

    private void AppTabs_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source != AppTabs || RepoScroll is null || LocalAppsPanel is null || RepositoryActions is null) return;
        bool localApps = AppTabs.SelectedIndex == 1;
        RepoScroll.IsVisible = !localApps;
        RepositoryActions.IsVisible = !localApps;
        LocalAppsPanel.IsVisible = localApps;
    }

    private void History_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner) new HistoryWindow().Show(owner);
    }

    private readonly MainViewModel _mainViewModel;
    private readonly HomeViewModel _homeViewModel;
    private readonly DownloadStatusViewModel _downloadStatusViewModel;
    private readonly DaemonSession _session;
    private readonly RepositoryReorderController _repoReordering;
    
    public HomeView()
    {
        InitializeComponent();
        _mainViewModel = ((App)Application.Current!).MainViewModel;
        _homeViewModel = ((App)Application.Current!).HomeViewModel;
        _downloadStatusViewModel = ((App)Application.Current!).DownloadStatusViewModel;
        _session = ((App)Application.Current!).Session;
        DataContext = _homeViewModel;
        AttachedToVisualTree += (_, _) =>
        {
            _session.StatusChanged += Session_OnStatusChanged;
            Session_OnStatusChanged();
        };
        DetachedFromVisualTree += (_, _) => _session.StatusChanged -= Session_OnStatusChanged;
        CobPlatform.ItemsSource = Enum.GetNames<ProviderKind>().Prepend("Detect platform automatically").ToArray();
        CobTokenPlatform.ItemsSource = CobPlatform.ItemsSource;
        CobPlatform.SelectedIndex = CobTokenPlatform.SelectedIndex = 0;
        _repoReordering = new(this, RepoList, RepoScroll, RepoDragOverlay);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, LocalFiles_OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, LocalFiles_OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, LocalFiles_OnDragLeave, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, LocalFiles_OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => LocalFileDropOverlay.IsVisible = false;
    }

    internal void BeginRepoDrag(RepoEntryControl row, PointerPressedEventArgs e) => _repoReordering.Begin(row, e);

    private void Session_OnStatusChanged()
    {
        KeyringNotice.IsVisible = _session.Status?.KeyringLocked == true;
        if (_session.Status is not null) _ = ShowSavedTokensAsync();
    }

    private static ProviderKind? PlatformOf(ComboBox selection) =>
        selection.SelectedIndex > 0 ? Enum.Parse<ProviderKind>((string)selection.SelectedItem!) : null;

    /// <summary>Shows for which servers a token is saved. The daemon never sends the tokens.</summary>
    private async Task ShowSavedTokensAsync()
    {
        PatStatusResponse status;
        try { status = await _session.Client.GetTokenStatusAsync(); }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            _ = Logger.LogW($"The saved access tokens could not be listed: {exception.Message}");
            return;
        }
        List<ProviderInstance> servers = (status.Servers ?? []).Select(server => new ProviderInstance(server.Provider, server.Address)).ToList();
        if (status.HasPat) servers.Insert(0, ProviderInstance.GitHub);
        SavedTokens.ItemsSource = servers;
        TbxSavedTokens.IsVisible = servers.Count > 0;
    }

    private int _toastVersion;

    internal void ShowToast(string message) => _ = ShowToastAsync(message);

    internal async Task ShowToastAsync(string message, int milliseconds = 3000)
    {
        // A newer toast replaces this one; only the newest may close the popup.
        int version = ++_toastVersion;
        ToastText.Text = message;
        ToastPopup.IsOpen = true;
        await Task.Delay(milliseconds);
        if (version == _toastVersion) ToastPopup.IsOpen = false;
    }

    private void Control_OnLoaded(object? sender, RoutedEventArgs e)
    {
        PgbDownloading.DataContext = _downloadStatusViewModel;
        PgbDownloading.Bind(IsVisibleProperty, new Binding(nameof(_downloadStatusViewModel.IsUpdating)));
    }

    private async void BtnAddRepo_OnClick(object? sender, RoutedEventArgs e)
    {
        BtnAddRepo.IsEnabled = false;
        try
        {
            // The daemon applies the default asset rule and download folder and looks for the newest release.
            string url = TbxUrl.Text?.Trim() ?? "";
            if (url.Length > 0) await _session.Client.AddRepositoryAsync(url, PlatformOf(CobPlatform));
            else await _session.Client.AddRepositoryAsync(TbxOwner.Text?.Trim() ?? "", TbxRepo.Text?.Trim() ?? "", PlatformOf(CobPlatform), TbxServer.Text?.Trim());
        }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            await ShowToastAsync(exception.Message);
            return;
        }
        finally { BtnAddRepo.IsEnabled = true; }

        TbxUrl.Text = "";
        CobPlatform.SelectedIndex = 0;
        TbxOwner.Text = "";
        TbxRepo.Text = "";
        TbxServer.Text = "";
    }

    private async void BtnSearchForUpdates_OnClick(object? sender, RoutedEventArgs e) =>
        await ((App)Application.Current!).RunJobAsync(new StartJobRequest(JobKinds.Search), showNotification: false);

    public async void BtnUpdateAll_OnClick(object? sender, RoutedEventArgs e) =>
        await ((App)Application.Current!).RunJobAsync(new StartJobRequest(JobKinds.Update));

    private async void BtnSetPat_OnClick(object? sender, RoutedEventArgs e)
    {
        string server = TbxTokenServer.Text?.Trim() ?? "";
        // An empty token would silently replace (and so remove) the saved one.
        string token = TbxPat.Text?.Trim() ?? "";
        if (token.Length == 0)
        {
            await ShowToastAsync("Enter a personal access token first. Use Remove to delete a saved token.");
            return;
        }

        try { await _session.Client.SetTokenAsync(token, server, PlatformOf(CobTokenPlatform)); }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            await ShowToastAsync(exception.Message);
            return;
        }
        TbxPat.Text = "";
        TbxTokenServer.Text = "";
        CobTokenPlatform.SelectedIndex = 0;
        await ShowSavedTokensAsync();
        await ShowToastAsync("Personal access token saved successfully!");
    }

    private void PgbDownloading_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _ = Logger.LogD("Opening operation status");
        _downloadStatusViewModel.Show();
    }

    private async void BtnRemovePat_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProviderInstance server }) return;
        try { await _session.Client.RemoveTokenAsync(server.Kind == ProviderKind.GitHub ? null : server.BaseUrl); }
        catch (Exception exception) when (DaemonSession.IsExpected(exception))
        {
            await ShowToastAsync(exception.Message);
            return;
        }
        await ShowSavedTokensAsync();
        await ShowToastAsync("Personal access token removed.");
    }

    /// <summary>The daemon never opens the keyring's password dialog; this app may, because the user asked.</summary>
    private async void BtnUnlockKeyring_OnClick(object? sender, RoutedEventArgs e)
    {
        BtnUnlockKeyring.IsEnabled = false;
        try
        {
            await Task.Run(() => AccessToken.UnlockKeyring());
            // Makes the daemon look again, which updates the status.
            await ShowSavedTokensAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _ = Logger.LogW($"The keyring was not unlocked ({exception.GetType().Name})");
            await ShowToastAsync("The keyring could not be unlocked.");
        }
        finally { BtnUnlockKeyring.IsEnabled = true; }
    }

    private void InputElement_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _mainViewModel.SwitchPage(ViewNames.Settings);
    }
}

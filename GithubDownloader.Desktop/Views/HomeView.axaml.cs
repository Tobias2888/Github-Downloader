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
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Desktop.Services;
using SecretsLib;
using LoggerLib;

namespace GithubDownloader.Desktop.Views;

public partial class HomeView : UserControl
{
    private bool _installingLocalFiles;

    private async void InstallLocal_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_downloadStatusViewModel.IsUpdating) { _downloadStatusViewModel.Show(); return; }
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
        bool accepted = !_installingLocalFiles && !_downloadStatusViewModel.IsUpdating
            && (e.DragEffects & DragDropEffects.Copy) != 0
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
        bool accepted = !_installingLocalFiles && !_downloadStatusViewModel.IsUpdating
            && (e.DragEffects & DragDropEffects.Copy) != 0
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
        if (_installingLocalFiles || _downloadStatusViewModel.IsUpdating || paths.Count == 0) return;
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

            // Recheck after any folder selection, since another operation may have started while the dialog was open.
            if (_downloadStatusViewModel.IsUpdating) return;
            await _downloadStatusViewModel.RunAsync(async () =>
            {
                bool allInstalled = true;
                foreach ((string path, string? destination) in installations)
                {
                    bool succeeded = await LocalFileInstaller.InstallAsync(path,
                        _downloadStatusViewModel.LogStatus, _downloadStatusViewModel.LogProgress, App.Installation, destination,
                        (directory, candidates) => ArchiveExecutablePicker.SelectAsync(this, directory, candidates), operationProgress: _downloadStatusViewModel.ReportProgress);
                    allInstalled &= succeeded;
                }
                return allInstalled;
            }, paths.Count == 1 ? "Install local file" : "Install local files");
            LocalAppsPanel.Refresh();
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
        if (localApps) LocalAppsPanel.Refresh();
    }

    private void History_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner) new HistoryWindow().Show(owner);
    }

    private readonly MainViewModel _mainViewModel;
    private readonly HomeViewModel _homeViewModel;
    private readonly DownloadStatusViewModel _downloadStatusViewModel;
    private readonly RepositoryReorderController _repoReordering;
    
    public HomeView()
    {
        InitializeComponent();
        _mainViewModel = ((App)Application.Current!).MainViewModel;
        _homeViewModel = ((App)Application.Current!).HomeViewModel;
        _downloadStatusViewModel = ((App)Application.Current!).DownloadStatusViewModel;
        DataContext = _homeViewModel;
        _repoReordering = new(this, RepoList, RepoScroll, RepoDragOverlay);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, LocalFiles_OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, LocalFiles_OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, LocalFiles_OnDragLeave, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, LocalFiles_OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => LocalFileDropOverlay.IsVisible = false;
    }

    internal void BeginRepoDrag(RepoEntryControl row, PointerPressedEventArgs e) => _repoReordering.Begin(row, e);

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
        
        CheckForGlobalUpdates();
    }

    private async void BtnAddRepo_OnClick(object? sender, RoutedEventArgs e)
    {
        // The release check below would be skipped while another operation runs, saving the repo without release info.
        if (_downloadStatusViewModel.IsUpdating)
        {
            _downloadStatusViewModel.Show();
            await ShowToastAsync("Wait for the current operation to finish, then add the repository.");
            return;
        }

        Repo? repo;
        if (!string.IsNullOrEmpty(TbxUrl.Text))
        {
            repo = await UpdateManager.AddRepo(TbxUrl.Text);
        }
        else
        {
            repo = await UpdateManager.AddRepo(TbxOwner.Text ?? "", TbxRepo.Text ?? "");
        }

        if (repo == null)
        {
            await ShowToastAsync("Failed to fetch repo");
            return;
        }

        if (IsAlreadyTracked(UpdateManager.Repos, repo.Name))
        {
            await ShowToastAsync($"{repo.Name} is already tracked.");
            return;
        }

        if (_downloadStatusViewModel.IsUpdating)
        {
            _downloadStatusViewModel.Show();
            await ShowToastAsync("Wait for the current operation to finish, then add the repository.");
            return;
        }
        
        repo.AssetRule = _mainViewModel.AppSettings.Shared.DefaultAssetRule;
        repo.DownloadPath = _mainViewModel.AppSettings.Shared.GlobalDownloadPath;

        await _downloadStatusViewModel.RunAsync(() =>
            UpdateManager.SearchForUpdates(repo, _downloadStatusViewModel.LogStatus), showNotification: false);
        
        UpdateManager.Repos.Add(repo);
        FileManager.SaveRepos();
        await ((App)Application.Current!).Notifications.NotifyUpdatesAvailableAsync(UpdateManager.Repos);

        TbxUrl.Text = "";
        TbxOwner.Text = "";
        TbxRepo.Text = "";
    }

    private async void BtnSearchForUpdates_OnClick(object? sender, RoutedEventArgs e)
    {
        await _downloadStatusViewModel.RunAsync(() =>
            UpdateManager.SearchForUpdates(UpdateManager.Repos, _downloadStatusViewModel.LogStatus), showNotification: false);

        CheckForGlobalUpdates();
        FileManager.SaveRepos();
        await ((App)Application.Current!).Notifications.NotifyUpdatesAvailableAsync(UpdateManager.Repos);
    }
    
    public async void BtnUpdateAll_OnClick(object? sender, RoutedEventArgs e)
    {
        await ((App)Application.Current!).RunDownloadsAsync(cancellationToken => UpdateManager.UpdateReposAsync(UpdateManager.Repos,
            _downloadStatusViewModel.LogStatus, _downloadStatusViewModel.LogProgress, App.Installation,
            operationProgress: _downloadStatusViewModel.ReportProgress, cancellationToken: cancellationToken,
            selectArchiveExecutable: ((App)Application.Current!).SelectRepositoryArchiveExecutableAsync),
            UpdateManager.Repos.Where(repo => !repo.ExcludedFromDownloadAll && !repo.IsUpToDate));
        
        CheckForGlobalUpdates();
        FileManager.SaveRepos();
    }

    internal static bool IsAlreadyTracked(IEnumerable<Repo> repositories, string name) =>
        repositories.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase));

    private static void CheckForGlobalUpdates() => ((App)Application.Current!).UpdateIcon();

    private async void BtnSetPat_OnClick(object? sender, RoutedEventArgs e)
    {
        // An empty token would silently replace (and so remove) the saved one.
        string token = TbxPat.Text?.Trim() ?? "";
        if (token.Length == 0)
        {
            await ShowToastAsync("Enter a personal access token first. Use Remove to delete the saved token.");
            return;
        }

        _ = Logger.LogI("Saving personal access token");
        SecretsManager.StoreSecret("pat", token);
        _ = Logger.LogI("Personal access token saved");
        TbxPat.Text = "";
        await ShowToastAsync("Personal access token saved successfully!");
    }

    private void PgbDownloading_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _ = Logger.LogD("Opening operation status");
        _downloadStatusViewModel.Show();
    }

    private void BtnRemovePat_OnClick(object? sender, RoutedEventArgs e)
    {
        _ = Logger.LogI("Removing personal access token");
        SecretsManager.ClearSecret("pat");
        _ = Logger.LogI("Personal access token removed");
        ShowToast("Personal access token removed.");
    }

    private void InputElement_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _mainViewModel.SwitchPage(ViewNames.Settings);
    }
}

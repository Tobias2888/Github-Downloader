using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Contracts;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Converters;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.ViewModels;
using LoggerLib;
using ColorTextBlock.Avalonia;

namespace GithubDownloader.Desktop.Views;

public partial class RepoDetailsView : UserControl
{
    private bool _refreshingVersion;
    private readonly MainViewModel _mainViewModel;
    private readonly RepoDetailsViewModel _repoDetailsViewModel;
    private Repo? _observedRepo;

    public RepoDetailsView()
    {
        InitializeComponent();
        _mainViewModel = ((App)Application.Current!).MainViewModel;
        _repoDetailsViewModel = ((App)Application.Current!).RepoDetailsViewModel;
        DataContext = _repoDetailsViewModel;
        // Repositories live as long as the app and would keep this page in memory.
        DetachedFromVisualTree += (_, _) => ObserveRepo(null);
    }

    private void ObserveRepo(Repo? repo)
    {
        if (_observedRepo is not null) _observedRepo.PropertyChanged -= Repo_OnPropertyChanged;
        _observedRepo = repo;
        if (_observedRepo is not null) _observedRepo.PropertyChanged += Repo_OnPropertyChanged;
    }

    private void Control_OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        if (Design.IsDesignMode) return;
        
        ObserveRepo(repo);
        UpdateDownloadSettingsVisibility();
        
        TbxDownloadPath.DataContext = repo;
        TbxDownloadPath.Bind(
            TextBox.TextProperty,
            new Binding(nameof(repo.DownloadPath)));

        TbxRepoName.DataContext = repo;
        TbxRepoName.Bind(TextBlock.TextProperty, new Binding(nameof(repo.Name)));
        
        TbxDescription.DataContext = repo;
        TbxDescription.Bind(TextBlock.TextProperty, new Binding(nameof(repo.Description)));

        CobReleaseChannel.SelectedIndex = repo.IncludePrereleases ? 1 : 0;
        CobReleaseChannel.SelectionChanged += async (o, args) =>
        {
            if (_refreshingVersion) return;
            bool includePrereleases = CobReleaseChannel.SelectedIndex == 1;
            if (includePrereleases == repo.IncludePrereleases) return;
            if (!CanChangeRelease())
            {
                RevertSelection(() => CobReleaseChannel.SelectedIndex = repo.IncludePrereleases ? 1 : 0);
                return;
            }
            repo.IncludePrereleases = includePrereleases;
            await RefreshReleaseAsync();
        };

        CobVersion.ItemsSource = repo.Tags;
        int targetTagIndex = repo.Tags.IndexOf(repo.TargetTag);
        CobVersion.SelectedIndex = targetTagIndex >= 0
            ? targetTagIndex
            : (repo.Tags.Count > 0 ? 0 : -1);
        CobVersion.SelectionChanged += async (o, args) =>
        {
            if (_refreshingVersion) return;
            int selectedIndex = CobVersion.SelectedIndex;
            if (selectedIndex < 0 || selectedIndex >= repo.Tags.Count) return;
            string tag = repo.Tags[selectedIndex];
            if (tag == repo.TargetTag) return;
            if (!CanChangeRelease())
            {
                RevertSelection(() => CobVersion.SelectedItem = repo.TargetTag);
                return;
            }
            repo.TargetTag = tag;
            
            await RefreshReleaseAsync();
        };
        
        ShowVersions(repo);
        
        TbxUpdateVersion.DataContext = repo;
        TbxUpdateVersion.Bind(
            TextBlock.TextProperty,
            new MultiBinding
            {
                StringFormat = "{0} -> {1}",
                Bindings =
                {
                    new Binding(nameof(repo.CurrentVersion)),
                    new Binding(nameof(repo.Tag)),
                }
            });
        TbxUpdateVersion.Bind(IsVisibleProperty, new Binding(nameof(repo.HasUpdate)));

        TbxGithubLink.DataContext = repo;
        TbxGithubLink.Bind(TextBlock.TextProperty, new Binding(nameof(repo.GitHubLink)));
        
        PopulateChangelog(repo.LatestChangelog);
        
        TbxReleaseDate.DataContext = repo;
        TbxReleaseDate.Bind(
            TextBlock.TextProperty,
            new Binding(nameof(repo.ReleaseDate))
            {
                Converter = new ReleaseDateStringToFormattedConverter()
            });

        TglRenameFile.IsChecked = repo.NewFileName != "";
        TbxRenameFile.IsVisible = TglRenameFile.IsChecked == true;
        TbxRenameFile.Text = repo.NewFileName;
    }

    /// <summary>Changing the channel or version clears the offered release, which a running update still needs.</summary>
    private bool CanChangeRelease()
    {
        App application = (App)Application.Current!;
        if (_repoDetailsViewModel.Repo is not Repo repo || !application.Session.IsInUse(repo)) return true;
        application.ShowProblem($"Wait until the running operation of {repo.Name} is finished, then change the version.");
        return false;
    }

    private void RevertSelection(Action revert)
    {
        // Revert after the current selection change has finished.
        Dispatcher.UIThread.Post(() =>
        {
            _refreshingVersion = true;
            try { revert(); }
            finally { _refreshingVersion = false; }
        });
    }

    private void Control_OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_observedRepo is not null) _observedRepo.PropertyChanged -= Repo_OnPropertyChanged;
        _observedRepo = null;
    }

    private void Repo_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        if (e.PropertyName is nameof(Repo.SelectedAssetName) or nameof(Repo.SaveFileAnyway))
            UpdateDownloadSettingsVisibility();
        if (e.PropertyName is nameof(Repo.Tags) or nameof(Repo.TargetTag) or nameof(Repo.IncludePrereleases)) ShowRelease(repo);
        if (e.PropertyName is nameof(Repo.Tag) or nameof(Repo.CurrentVersion) or nameof(Repo.SkippedTags) or nameof(Repo.HasUpdate)) ShowVersions(repo);
        if (e.PropertyName == nameof(Repo.NewFileName) && TbxRenameFile.Text != repo.NewFileName)
        {
            // Changed in another interface.
            TglRenameFile.IsChecked = TbxRenameFile.IsVisible = repo.NewFileName != "";
            TbxRenameFile.Text = repo.NewFileName;
        }
        if (e.PropertyName == nameof(Repo.LatestChangelog))
            PopulateChangelog(repo.LatestChangelog);
    }

    private void UpdateDownloadSettingsVisibility()
    {
        Repo? repo = _repoDetailsViewModel.Repo;
        if (repo is null) return;

        string extension = Path.GetExtension(repo.SelectedAssetName).ToLowerInvariant();
        BtnDesktopEntryArguments.IsVisible = OperatingSystem.IsLinux()
            && (extension == ".appimage" || repo.InstalledAppImageId.Length > 0
                || ArchiveExtractor.IsSupportedArchive(repo.SelectedAssetName) || repo.ArchiveInstallation is not null);
        StpSaveFileAnyway.IsVisible = UpdateManager.IsInstallerAsset(repo.SelectedAssetName);
        bool installsLinuxPackage = RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            && UpdateManager.IsInstallerAsset(repo.SelectedAssetName)
            && (extension is ".deb" or ".appimage" || InstallationManager.IsArchPackageFile(repo.SelectedAssetName));
        StpDownloadPath.IsVisible = !installsLinuxPackage || repo.SaveFileAnyway;
    }
    private void ResetAssetRule_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        repo.AssetRule = _mainViewModel.AppSettings.Shared.DefaultAssetRule;
    }

    private async void Arguments_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo || TopLevel.GetTopLevel(this) is not Window owner) return;
        App application = (App)Application.Current!;
        DesktopEntryArgumentsDialog dialog = new(repo.DesktopEntryArguments, arguments =>
            application.Session.Client.UpdateRepositoryAsync(repo.Id, new UpdateRepoRequest(DesktopEntryArguments: arguments)));
        await dialog.ShowDialog(owner);
    }

    private async Task RefreshReleaseAsync()
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        await ((App)Application.Current!).RunJobAsync(new StartJobRequest(JobKinds.Search, [repo.Id]), showNotification: false);
    }

    private void ShowRelease(Repo repo)
    {
        _refreshingVersion = true;
        try
        {
            CobReleaseChannel.SelectedIndex = repo.IncludePrereleases ? 1 : 0;
            CobVersion.ItemsSource = repo.Tags;
            CobVersion.SelectedItem = repo.TargetTag;
        }
        finally { _refreshingVersion = false; }
    }

    /// <summary>Says which version is installed and which are skipped, so that they cannot be mixed up.</summary>
    private void ShowVersions(Repo repo)
    {
        string version = repo.CurrentVersion;
        string installed = version.Length == 0 ? "Not installed"
            : $"{(repo.IsDownloadOnly && repo.LastDownloadTag.Length > 0 ? "Downloaded" : "Installed")}: {version}";
        TbxVersion.Text = installed;
        TbxVersion.IsVisible = !repo.HasUpdate;
        BtnSkip.Content = $"Skip {repo.Tag}";
        TbxSkippedOffer.Text = $"{repo.Tag} is marked as skipped, so it is not offered as an update. You are asked before it is installed.";
        TbxSkippedHint.Text = $"These versions are not offered as updates. {installed}"
            + (repo.SkippedTags.Contains(version) ? ". It is on this list too, but stays installed." : ".");
    }

    private void PopulateChangelog(string? text)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            MarkdownChangelog.Markdown = "No changelog available for this release.";
            return;
        }

        MarkdownChangelog.Markdown = ChangelogMarkdown.Prepare(text);
        string baseUrl = repo.GitHubLink.TrimEnd('/');
        foreach (CTextBlock block in MarkdownChangelog.GetLogicalDescendants().OfType<CTextBlock>().ToArray())
        {
            if (block.Classes.Contains("ListMarker"))
            {
                // Markdown.Avalonia chooses a shape from *, - or +. Use nesting like a browser does.
                if (block.Text is "•" or "○" or "▪" or "❏")
                {
                    int depth = block.GetLogicalAncestors().OfType<Grid>()
                        .Count(grid => grid.Classes.Contains("List"));
                    block.Content = new()
                    {
                        new CRun { Text = depth switch { <= 1 => "•", 2 => "○", _ => "▪" } }
                    };
                }
                continue;
            }

            // Add issue links after parsing, preserving Markdown links and code spans.
            CInline[] content = GitHubIssueLinker.Linkify(block.Content, baseUrl, repo.Provider, OpenUrl).ToArray();
            block.Content.Clear();
            block.Content.AddRange(content);
        }
    }

    /// <summary>Links come from the platform and the author of the changelog. Any other scheme could start a program.</summary>
    internal static bool TryGetWebAddress(string? url, out string address)
    {
        bool valid = Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        address = valid ? uri!.AbsoluteUri : "";
        return valid;
    }

    private static void OpenUrl(string url)
    {
        if (!TryGetWebAddress(url, out string address))
        {
            _ = Logger.LogW("A repository link was not opened because it is not a web address");
            return;
        }

        _ = Logger.LogI("Opening repository link in browser");
        Process.Start(new ProcessStartInfo
        {
            FileName = address,
            UseShellExecute = true
        });
    }

    private void BtnBack_OnClick(object? sender, RoutedEventArgs e)
    {
        _mainViewModel.SwitchPage(ViewNames.Home);
    }
    
    private async void BtnFilePicker_OnClick(object? sender, RoutedEventArgs e)
    {
        _ = Logger.LogI("Repository download folder selection requested");
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "Select folder",
                AllowMultiple = false
            });

        if (folders.Count <= 0)
        {
            _ = Logger.LogI("Repository download folder selection cancelled");
            return;
        }
        
        if (_repoDetailsViewModel.Repo == null)
        {
            return;
        }
        string path = folders[0].Path.LocalPath;
        _repoDetailsViewModel.Repo.DownloadPath = path;
    }

    private void TbxGithubLink_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is TextBlock { Text: string url }) OpenUrl(url);
    }

    private async void BtnUpdate_OnClick(object? sender, RoutedEventArgs e)
    {
        await UpdateRepoAsync(false);
    }

    private async void BtnReinstall_OnClick(object? sender, RoutedEventArgs e)
    {
        await UpdateRepoAsync(true);
    }

    private async Task UpdateRepoAsync(bool reinstall)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        await ((App)Application.Current!).UpdateRepoAsync(repo, reinstall, true);
    }

    private async void BtnSkip_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is Repo repo) await ChangeSkippedAsync(repo, new UpdateRepoRequest(SkipTag: repo.Tag));
    }

    private async void BtnUnskip_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is Repo repo && sender is Button { DataContext: string tag })
            await ChangeSkippedAsync(repo, new UpdateRepoRequest(UnskipTag: tag));
    }

    /// <summary>The daemon then looks for the release to offer by itself.</summary>
    private static async Task ChangeSkippedAsync(Repo repo, UpdateRepoRequest request)
    {
        App application = (App)Application.Current!;
        await application.TryAsync(() => application.Session.Client.UpdateRepositoryAsync(repo.Id, request));
    }

    private async void BtnUninstall_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is Repo repo)
            await ((App)Application.Current!).UninstallRepoAsync(repo);
    }

    private void TglRenameFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        _ = Logger.LogI("Repository file-renaming option changed");
        bool rename = TglRenameFile.IsChecked == true;
        TbxRenameFile.IsVisible = rename;
        if (!rename) repo.NewFileName = "";
    }

    private void TbxRenameFile_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_repoDetailsViewModel.Repo is not Repo repo) return;
        string newFileName = TbxRenameFile.Text ?? "";
        repo.NewFileName = newFileName;
    }
}

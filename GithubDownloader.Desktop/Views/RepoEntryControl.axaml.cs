using System;
using System.Threading.Tasks;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.ViewModels;
using GithubDownloader.Core.Models;
using GithubDownloader.Desktop.Services;
using LoggerLib;

namespace GithubDownloader.Desktop.Views;

public partial class RepoEntryControl : UserControl
{
    private readonly MainViewModel _mainViewModel;
    private readonly RepoDetailsViewModel _repoDetailsViewModel;
    private Repo? _boundRepo;

    public RepoEntryControl()
    {
        InitializeComponent();
        this.FindControl<Border>("DragHandle")!.Cursor = SystemDragCursors.OpenHand;
        _mainViewModel = ((App)Application.Current!).MainViewModel;
        _repoDetailsViewModel = ((App)Application.Current!).RepoDetailsViewModel;
        DataContextChanged += (_, _) => BindRepo(DataContext as Repo);
        ShowLauncherButtons(null, false);
        BindRepo(DataContext as Repo);
        AttachedToVisualTree += (_, _) => BindRepo(DataContext as Repo);
        // Repositories live as long as the app: they would keep this row, and with it the whole window, in memory.
        DetachedFromVisualTree += (_, _) => ObserveRepo(null);
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void DragHandle_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            this.FindAncestorOfType<HomeView>()?.BeginRepoDrag(this, e);
    }

    private async void BtnUpdate_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Repo repo) return;

        await ((App)Application.Current!).UpdateRepoAsync(repo);
    }

    private void BtnMore_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Repo repo) return;
        
        _repoDetailsViewModel.Repo = repo;
        _mainViewModel.SwitchPage(ViewNames.RepoDetails);
    }

    private async Task UpdateLauncherButtonsAsync(Repo? repo)
    {
        ShowLauncherButtons(repo, repo is not null && RepoAppRuntime.CouldOpen(repo));
        if (repo is null || !OperatingSystem.IsLinux()) return;
        bool available = await RepoAppRuntime.CanOpenAsync(repo);
        if (ReferenceEquals(_boundRepo, repo)) ShowLauncherButtons(repo, available);
    }

    private void ShowLauncherButtons(Repo? repo, bool available)
    {
        Button open = this.FindControl<Button>("BtnOpen")!;
        open.IsVisible = OperatingSystem.IsLinux() && repo is not null;
        open.IsEnabled = available;
        ToolTip.SetTip(open, available ? "Open installed app" : "No supported application-menu launcher is available.");
        this.FindControl<Button>("BtnLogs")!.IsVisible = OperatingSystem.IsLinux() && available;
    }

    private void BindRepo(Repo? repo)
    {
        // Setting the data and attaching the row both end up here.
        if (ReferenceEquals(_boundRepo, repo)) return;
        ObserveRepo(repo);
        _ = UpdateLauncherButtonsAsync(repo);
    }

    private void ObserveRepo(Repo? repo)
    {
        if (_boundRepo is not null) _boundRepo.PropertyChanged -= RepoOnPropertyChanged;
        _boundRepo = repo;
        if (_boundRepo is not null) _boundRepo.PropertyChanged += RepoOnPropertyChanged;
    }

    private void RepoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Repo.AssetNames) || sender is not Repo repo) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(DataContext, repo)) return;
            ComboBox? selection = this.FindControl<ComboBox>("AssetSelection");
            if (selection is not null) selection.SelectedIndex = repo.DownloadAssetIndex;
        }, DispatcherPriority.Background);
    }

    private void BtnOpen_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Repo repo) return;
        if (!RepoAppRuntime.TryOpen(repo, out RepoAppLogSession? session, out string error) || session is null)
        {
            _ = Logger.LogW(error);
            this.FindAncestorOfType<HomeView>()?.ShowToast(error);
        }
    }

    private void BtnLogs_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Repo repo) return;
        RepoAppLogSession session = RepoAppRuntime.GetSession(repo) ?? new RepoAppLogSession(repo.Name);
        if (!session.HasOutput) session.Add("ghd", "No output has been captured. Use Open to start this app from GHD.");
        RepoAppLogsWindow window = new(session);
        if (TopLevel.GetTopLevel(this) is Window owner) window.Show(owner);
        else window.Show();
    }

    private async void BtnRemove_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Repo repo) return;
        App application = (App)Application.Current!;
        await application.TryAsync(() => application.Session.Client.RemoveRepositoryAsync(repo.Id));
    }
}

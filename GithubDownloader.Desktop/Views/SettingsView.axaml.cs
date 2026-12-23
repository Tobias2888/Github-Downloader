using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.ViewModels;

namespace GithubDownloader.Desktop.Views;

public partial class SettingsView : UserControl
{
    private readonly MainViewModel _mainViewModel;
    
    public SettingsView()
    {
        InitializeComponent();
        _mainViewModel = ((App)Application.Current!).MainViewModel;
        SettingsViewModel model = new();
        DataContext = model;
        AttachedToVisualTree += (_, _) => model.Attach();
        DetachedFromVisualTree += (_, _) => model.Detach();
    }

    private void ImgBack_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _mainViewModel.SwitchPage(ViewNames.Home);
    }

    private void ReinstallAll_OnClick(object? sender, RoutedEventArgs e)
    {
        int count = ((App)Application.Current!).Session.Repos.Count;
        ReinstallQuestion.Text = count == 0 ? "No repositories to reinstall."
            : $"Re-download and reinstall all {count} repositories?";
        ConfirmReinstall.IsEnabled = count > 0;
        ReinstallConfirmation.IsVisible = true;
    }

    private void CancelReinstall_OnClick(object? sender, RoutedEventArgs e) =>
        ReinstallConfirmation.IsVisible = false;

    private void SaveCrashReportsServer_OnClick(object? sender, RoutedEventArgs e) =>
        ((SettingsViewModel)DataContext!).SaveCrashReportsServer();

    private void SaveWebPort_OnClick(object? sender, RoutedEventArgs e) => ((SettingsViewModel)DataContext!).SaveWebPort();

    private void ConfirmNetworkAccess_OnClick(object? sender, RoutedEventArgs e) => ((SettingsViewModel)DataContext!).ConfirmNetworkAccess();

    private void CancelNetworkAccess_OnClick(object? sender, RoutedEventArgs e) => ((SettingsViewModel)DataContext!).CancelNetworkAccess();

    private void ShowLog_OnClick(object? sender, RoutedEventArgs e) => ((App)Application.Current!).ShowDaemonLog(null);

    private void SaveLocalInstallerRetention_OnClick(object? sender, RoutedEventArgs e) =>
        ((SettingsViewModel)DataContext!).SaveLocalInstallerRetention();

    private void ConfirmLocalInstallerRetention_OnClick(object? sender, RoutedEventArgs e) =>
        ((SettingsViewModel)DataContext!).ConfirmLocalInstallerRetention();

    private void CancelLocalInstallerRetention_OnClick(object? sender, RoutedEventArgs e) =>
        ((SettingsViewModel)DataContext!).CancelLocalInstallerRetention();

    private async void ConfirmReinstall_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!ReinstallConfirmation.IsVisible || !ConfirmReinstall.IsEnabled) return;
        ReinstallConfirmation.IsVisible = false;
        await ((App)Application.Current!).ReinstallAllReposAsync();
    }

    private void NotificationTimePicker_OnTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        TimePickerPresenter? presenter = e.NameScope.Find<TimePickerPresenter>("PART_PickerPresenter");
        if (presenter is null) return;

        presenter.TemplateApplied += (_, args) =>
        {
            DateTimePickerPanel? hours = args.NameScope.Find<DateTimePickerPanel>("PART_HourSelector");
            DateTimePickerPanel? minutes = args.NameScope.Find<DateTimePickerPanel>("PART_MinuteSelector");
            if (hours is not null) new TimePickerScrollAnimation(hours);
            if (minutes is not null) new TimePickerScrollAnimation(minutes);
        };
    }
}

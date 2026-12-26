using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GithubDownloader.Core;
using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.ViewModels;

namespace GithubDownloader.Desktop;

/// <summary>How the main window looked when it was closed to the tray, so that it opens the same way again.</summary>
/// <param name="ConfiguredState">The state chosen in the settings at that time; a new choice counts more than the last state.</param>
/// <param name="Size">Null if the window was not in its normal state.</param>
internal sealed record WindowPlacement(WindowState State, WindowState ConfiguredState, Size? Size, PixelPoint Position);

public partial class MainWindow : Window
{
    private readonly MainViewModel _mainViewModel;
    private readonly WindowState _initialState;
    
    public MainWindow() : this(null) { }

    internal MainWindow(WindowPlacement? last)
    {
        InitializeComponent();
        _mainViewModel = ((App)Application.Current!).MainViewModel;
        DataContext = _mainViewModel;

        WindowState configured = _mainViewModel.AppSettings.WindowState;
        _initialState = last is not null && last.ConfiguredState == configured ? last.State : configured;
        if (_initialState == WindowState.Minimized) _initialState = WindowState.Normal;
        if (last?.Size is not Size size) return;
        Width = size.Width;
        Height = size.Height;
        // The screen may be gone since.
        if (Screens.All.Any(screen => screen.WorkingArea.Contains(last.Position))) Position = last.Position;
    }

    private void Control_OnLoaded(object? sender, RoutedEventArgs e)
    {
        Title = $"Github Downloader - {AppInfo.Version}";
        WindowState = _initialState;
    }

    private void OpenWebUi_OnClick(object? sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("http://localhost:2008") { UseShellExecute = true });

    private void CloseNotice_OnClick(object? sender, RoutedEventArgs e) => _mainViewModel.Notice = null;

    /// <summary>The app goes on in the tray. The window is not only hidden, because it would keep all of its memory.</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // Otherwise the closed window would go on showing the pages of the next one.
        DataContext = null;
        ((App)Application.Current!).MainWindowClosed(this, _placement);
    }

    private WindowPlacement _placement = new(WindowState.Normal, WindowState.Normal, null, default);

    // The size and position are no longer known once the window is closed.
    private void Window_OnClosing(object? sender, WindowClosingEventArgs e) =>
        _placement = new WindowPlacement(WindowState, _mainViewModel.AppSettings.WindowState,
            WindowState == WindowState.Normal ? ClientSize : null, Position);
}

using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using GithubDownloader.Desktop.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace GithubDownloader.Desktop.Views;

public partial class LocalAppSettingsDialog : Window
{
    private LocalApp _app;

    public LocalAppSettingsDialog() : this(new LocalApp
    {
        Id = "preview", FileName = "app.zip", InstallationName = "local/app", Kind = LocalAppKind.Archive
    }) { }

    public LocalAppSettingsDialog(LocalApp app)
    {
        InitializeComponent();
        _app = app;
        DataContext = app;
        AppTitle.Text = app.Name + " settings";
    }

    private Task ChangeAsync(UpdateLocalAppRequest request) =>
        ((App)Avalonia.Application.Current!).Session.Client.UpdateLocalAppAsync(_app.Id, request);

    private async void Arguments_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopEntryArgumentsDialog dialog = new(_app.DesktopEntryArguments, async arguments =>
        {
            await ChangeAsync(new UpdateLocalAppRequest(DesktopEntryArguments: arguments));
            _app = _app with { DesktopEntryArguments = arguments };
        });
        await dialog.ShowDialog(this);
    }

    private async void DesktopEntryName_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopEntryNameDialog dialog = new(_app.DesktopEntryName, async name =>
        {
            await ChangeAsync(new UpdateLocalAppRequest(DesktopEntryName: name));
            _app = _app with { DesktopEntryName = name };
        });
        await dialog.ShowDialog(this);
    }

    private async void ChooseIcon_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Choose an icon for {_app.Name}", AllowMultiple = false,
                SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(_app.ExtractionDirectory),
                FileTypeFilter = [new FilePickerFileType("Application icons")
                {
                    Patterns = ["*.png", "*.svg", "*.xpm", "*.PNG", "*.SVG", "*.XPM"]
                }]
            });
            if (files.Count == 0) return;
            string path = files[0].TryGetLocalPath() ?? throw new IOException("Choose an icon stored on this computer.");
            await ChangeAsync(new UpdateLocalAppRequest(IconPath: path));
            ShowStatus("Icon updated.", success: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException || DaemonSession.IsExpected(exception))
        {
            ShowStatus($"Could not change the archive app icon: {exception.Message}", success: false);
        }
    }

    private void ShowStatus(string text, bool success)
    {
        SettingsStatus.Text = text;
        SettingsStatus.Foreground = success ? Avalonia.Media.Brushes.LightGreen : Avalonia.Media.Brush.Parse("#FF9999");
        SettingsStatus.IsVisible = true;
    }

    private void Done_OnClick(object? sender, RoutedEventArgs e) => Close();
}

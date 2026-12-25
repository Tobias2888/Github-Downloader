using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Desktop.Services;

namespace GithubDownloader.Desktop.Views;

internal sealed record LogLine(string Text, IBrush Color)
{
    private static readonly IBrush Normal = Brush.Parse("#C7C7C7");
    private static readonly IBrush Warning = Brush.Parse("#FFCF80");
    private static readonly IBrush Error = Brush.Parse("#EC4C4C");

    internal static LogLine From(LogEntryResponse entry) => new(
        $"{entry.Time.ToLocalTime():MM-dd HH:mm:ss}  {(entry.JobId is null ? "" : $"[{entry.JobId}] ")}{entry.Text}",
        entry.Level switch { "Error" => Error, "Warning" => Warning, _ => Normal });
}

/// <summary>The daemon's log, updated while the window is open.</summary>
public partial class DaemonLogsWindow : Window
{
    private const int MaxLines = 3000;
    private const int FirstLines = 500;
    private readonly DaemonSession? _session;
    private readonly ObservableCollection<LogLine> _lines = [];
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private CancellationTokenSource? _reading;
    private bool _followsEnd = true;
    private bool _scrolling;

    public DaemonLogsWindow() => InitializeComponent();

    public DaemonLogsWindow(DaemonSession session, string? job) : this()
    {
        _session = session;
        Entries.ItemsSource = _lines;
        JobId.Text = job ?? "";
        _filterTimer.Tick += (_, _) => Restart();
        Opened += (_, _) => Restart();
        Closed += (_, _) =>
        {
            _filterTimer.Stop();
            _reading?.Cancel();
        };
    }

    internal ObservableCollection<LogLine> Lines => _lines;

    private void Level_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => RestartSoon();
    private void Job_OnTextChanged(object? sender, TextChangedEventArgs e) => RestartSoon();
    private void Close_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void RestartSoon()
    {
        if (_reading is null) return;
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void Restart()
    {
        _filterTimer.Stop();
        _reading?.Cancel();
        _reading = new CancellationTokenSource();
        _followsEnd = true;
        string level = LevelSelector.SelectedIndex switch { 1 => "warning", 2 => "error", _ => "info" };
        _ = ReadAsync(JobId.Text?.Trim() ?? "", level, _reading.Token);
    }

    private async Task ReadAsync(string job, string level, CancellationToken cancellation)
    {
        try
        {
            while (true)
            {
                // Starts over after the daemon was restarted.
                _lines.Clear();
                try
                {
                    LogStatus.Text = "";
                    await foreach (ServerEvent item in _session!.Client.FollowLogsAsync(job, level, FirstLines, cancellation)) Add(item.Read<LogEntryResponse>());
                }
                catch (Exception exception) when (DaemonSession.IsExpected(exception)) { LogStatus.Text = exception.Message; }
                await Task.Delay(2000, cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private void Add(LogEntryResponse entry)
    {
        _lines.Add(LogLine.From(entry));
        while (_lines.Count > MaxLines) _lines.RemoveAt(0);
        if (!_followsEnd || _scrolling) return;
        // Once for many lines, after they have their heights.
        _scrolling = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrolling = false;
            if (_followsEnd && _lines.Count > 0) Entries.ScrollIntoView(_lines.Count - 1);
        }, DispatcherPriority.Background);
    }

    /// <summary>Someone who scrolled up to read is not moved away by new lines.</summary>
    private void Entries_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // Only new lines or a new size change the extent; the user changes nothing but the offset.
        if (e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0 || e.OffsetDelta.Y == 0 || e.Source is not ScrollViewer scroll) return;
        _followsEnd = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 40;
    }
}

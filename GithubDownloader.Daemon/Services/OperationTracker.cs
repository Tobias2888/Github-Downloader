using GithubDownloader.Core.Operations;
using GithubDownloader.Core.Downloads;
using GithubDownloader.Core.Contracts;
using LoggerLib;
using OperationProgress = GithubDownloader.Core.Operations.OperationProgress;
using DownloadProgress = GithubDownloader.Core.Downloads.DownloadProgress;

namespace GithubDownloader.Daemon.Services;

public sealed class OperationTracker
{
    private const int MaxLogs = 1000;

    private readonly object _lock = new();
    private readonly List<OperationLogEntry> _logs = [];
    private long _lastSequence;

    private bool _isRunning;
    private string _title = "";
    private string _status = "";
    private double? _itemPercent;
    private DownloadProgress? _transfer;
    private bool _itemStarted;
    private bool _installing;
    private int _completedItems;
    private int _totalItems;
    private DateTime? _startedAt;
    private DateTime? _finishedAt;
    private bool? _success;
    private string? _error;
    private string? _currentItem;

    public void Start(string title, int totalItems)
    {
        _ = Logger.LogI($"Operation started (items {totalItems})");
        lock (_lock)
        {
            _logs.Clear();
            _isRunning = true;
            _title = title;
            _status = "Starting...";
            _itemPercent = null;
            _transfer = null;
            _itemStarted = false;
            _installing = false;
            _completedItems = 0;
            _totalItems = totalItems;
            _startedAt = DateTime.UtcNow;
            _finishedAt = null;
            _success = null;
            _error = null;
            _currentItem = null;
            AddLogUnsafe(title);
        }
    }

    public void Log(string message, string level = "info")
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        lock (_lock)
        {
            _status = message;
            if (_transfer is not null) _itemPercent = null;
            _transfer = null;
            if (message == "Installing Updates...") _installing = true;
            AddLogUnsafe(message, level);
        }
    }

    /// <summary>Names the repository that is being worked on.</summary>
    public void SetCurrentItem(string name)
    {
        lock (_lock) _currentItem = name;
    }

    /// <summary>Restarts the item count, for example when installing follows an update check.</summary>
    public void BeginItems(int totalItems)
    {
        lock (_lock)
        {
            _completedItems = 0;
            _totalItems = totalItems;
            _itemStarted = false;
            _itemPercent = null;
            _transfer = null;
        }
    }

    public void StartItem()
    {
        lock (_lock)
        {
            if (_itemStarted) _completedItems++;
            _itemStarted = true;
            _itemPercent = null;
            _transfer = null;
        }
    }

    public void SetOperationProgress(OperationProgress progress)
    {
        if (progress.StartsItem)
        {
            StartItem();
            return;
        }
        if (progress.Transfer is DownloadProgress transfer) SetTransferProgress(transfer);
        else
        {
            lock (_lock)
            {
                _transfer = null;
                _itemPercent = progress.Percent.HasValue ? Math.Clamp(progress.Percent.Value, 0, 100) : null;
                _status = progress.DisplayText;
            }
        }
    }

    public void SetTransferProgress(DownloadProgress progress)
    {
        lock (_lock)
        {
            _transfer = progress;
            _itemPercent = progress.Percent;
        }
    }

    public void SetItemPercent(double percent, string? status = null)
    {
        lock (_lock)
        {
            _itemPercent = Math.Clamp(percent, 0, 100);
            if (status is not null)
            {
                _status = status;
                _transfer = null;
            }
        }
    }

    public void Finish(bool success, string? error = null)
    {
        if (success) _ = Logger.LogI("Operation completed");
        else _ = Logger.LogE("Operation failed");
        lock (_lock)
        {
            _isRunning = false;
            _transfer = null;
            _success = success;
            _error = error;
            _finishedAt = DateTime.UtcNow;

            if (success)
            {
                _completedItems = _totalItems;
                AddLogUnsafe("Completed", "success");
            }
            else
            {
                AddLogUnsafe(error ?? "Operation failed", "error");
            }
        }
    }

    private void AddLogUnsafe(string message, string level = "info")
    {
        _logs.Add(new OperationLogEntry(DateTime.UtcNow, message, level, ++_lastSequence));
        if (_logs.Count > MaxLogs)
        {
            _logs.RemoveRange(0, _logs.Count - MaxLogs);
        }
    }

    /// <param name="afterSequence">Leaves out log lines up to this number.</param>
    public OperationProgressResponse Snapshot(long afterSequence = 0)
    {
        lock (_lock)
        {
            double? percent = null;
            if (_totalItems > 0)
            {
                percent = ((_completedItems + (_itemPercent ?? 0) / 100.0) / _totalItems) * 100.0;
            }
            else if (_itemPercent.HasValue)
            {
                percent = _itemPercent;
            }

            if (!_isRunning && _success == true) percent = 100;

            // Keep a sliver of the bar free while the install phase runs on top of finished downloads.
            if (_isRunning && _installing && percent.HasValue)
            {
                percent = Math.Min(percent.Value, 99);
            }

            if (percent.HasValue) percent = Math.Clamp(percent.Value, 0, 100);

            bool indeterminate = _isRunning && _itemPercent == null
                && (_transfer is not null || _completedItems == 0 && !_installing);
            if (indeterminate) percent = null;

            return new OperationProgressResponse(
                _isRunning,
                _title,
                _status,
                percent,
                indeterminate,
                _completedItems,
                _totalItems,
                _startedAt,
                _finishedAt,
                _success,
                _error,
                _logs.Where(entry => entry.Sequence > afterSequence).ToList(),
                _transfer,
                _currentItem
            );
        }
    }
}

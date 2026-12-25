using GithubDownloader.Desktop.Enums;
using GithubDownloader.Desktop.Models;
using LoggerLib;

namespace GithubDownloader.Desktop.ViewModels;

public class MainViewModel : ViewModelBase
{
    private ViewModelBase _currentPage = new HomeViewModel();
    public ViewModelBase CurrentPage
    {
        get => _currentPage;
        set
        {
            _currentPage = value;
            OnPropertyChanged();
        }
    }

    public void SwitchPage(ViewNames viewName)
    {
        _ = Logger.LogI($"Switch Page to {viewName}");
        CurrentPage = viewName switch
        {
            ViewNames.RepoDetails => new RepoDetailsViewModel(),
            ViewNames.Settings => new SettingsViewModel(),
            _ => new HomeViewModel()
        };
    }
    
    private bool _hasUpdates;

    public bool HasUpdates
    {
        get => _hasUpdates;
        set
        {
            if (_hasUpdates == value) return;
            _hasUpdates = value;
            OnPropertyChanged();
        }
    }
    
    private AppSettings _appSettings = new();

    public AppSettings AppSettings
    {
        get => _appSettings;
        set
        {
            if (_appSettings == value) return;
            _appSettings = value;
            OnPropertyChanged();
        }
    }

    private string? _connectionProblem;

    /// <summary>Why the background service cannot be used; shown until it can.</summary>
    public string? ConnectionProblem
    {
        get => _connectionProblem;
        set
        {
            if (_connectionProblem == value) return;
            _connectionProblem = value;
            OnPropertyChanged();
        }
    }

    private bool _isConnecting;

    /// <summary>The background service is still starting, so the repositories are not known yet.</summary>
    public bool IsConnecting
    {
        get => _isConnecting;
        set
        {
            if (_isConnecting == value) return;
            _isConnecting = value;
            OnPropertyChanged();
        }
    }

    private bool _isServerMode;
    public bool IsServerMode
    {
        get => _isServerMode;
        set
        {
            if (_isServerMode == value) return;
            _isServerMode = value;
            OnPropertyChanged();
        }
    }

    private string? _notice;

    /// <summary>Something that went wrong; shown until the user closes it.</summary>
    public string? Notice
    {
        get => _notice;
        set
        {
            if (_notice == value) return;
            _notice = value;
            OnPropertyChanged();
        }
    }
}
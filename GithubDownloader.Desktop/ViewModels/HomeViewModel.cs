using System.Collections.ObjectModel;
using Avalonia;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Desktop.ViewModels;

public class HomeViewModel : ViewModelBase
{
    public ObservableCollection<Repo> Repos => ((App)Application.Current!).Session.Repos;
}

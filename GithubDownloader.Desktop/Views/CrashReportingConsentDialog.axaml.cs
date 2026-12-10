using Avalonia.Controls;
using Avalonia.Interactivity;
using GithubDownloader.Core.Diagnostics;

namespace GithubDownloader.Desktop.Views;

/// <summary>Asks once whether anonymous crash reports may be sent. Closes with true, false, or null if dismissed.</summary>
public partial class CrashReportingConsentDialog : Window
{
    public CrashReportingConsentDialog()
    {
        InitializeComponent();
        Title = CrashReporting.ConsentQuestion;
        Question.Text = CrashReporting.ConsentQuestion;
        Details.Text = CrashReporting.ConsentDetails;
    }

    private void Decline_OnClick(object? sender, RoutedEventArgs e) => Close(false);

    private void Accept_OnClick(object? sender, RoutedEventArgs e) => Close(true);
}

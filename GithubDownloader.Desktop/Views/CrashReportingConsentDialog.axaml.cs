using Avalonia.Controls;
using Avalonia.Interactivity;
using GithubDownloader.Core.Diagnostics;

namespace GithubDownloader.Desktop.Views;

/// <summary>Asks once what may be sent to Crashdesk. Closes with the chosen level, or null if dismissed.</summary>
public partial class CrashReportingConsentDialog : Window
{
    public CrashReportingConsentDialog()
    {
        InitializeComponent();
        Title = CrashReporting.ConsentQuestion;
        Question.Text = CrashReporting.ConsentQuestion;
        Details.Text = CrashReporting.ConsentDetails;
        PrivacyNotice.NavigateUri = new(CrashReporting.PrivacyNotice);
    }

    private void Nothing_OnClick(object? sender, RoutedEventArgs e) => Close(DiagnosticsLevel.Off);

    private void Crashes_OnClick(object? sender, RoutedEventArgs e) => Close(DiagnosticsLevel.Crashes);

    private void Logs_OnClick(object? sender, RoutedEventArgs e) => Close(DiagnosticsLevel.CrashesAndLogs);
}

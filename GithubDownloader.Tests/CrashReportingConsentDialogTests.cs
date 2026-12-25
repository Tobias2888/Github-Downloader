using Avalonia.Controls;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Desktop.Views;
using Xunit;

namespace GithubDownloader.Tests;

[Collection("Repository dragging")]
public sealed class CrashReportingConsentDialogTests
{
    private readonly RepositoryDragApplication _application;
    public CrashReportingConsentDialogTests(RepositoryDragApplication application) => _application = application;

    [Fact]
    public async Task NoChoiceIsPreferredAndThePrivacyNoticeIsLinked()
    {
        await _application.Dispatch(() =>
        {
            CrashReportingConsentDialog dialog = new();
            dialog.Show();
            try
            {
                dialog.UpdateLayout();
                foreach (string name in new[] { "NothingButton", "CrashesButton", "LogsButton" })
                {
                    Button button = dialog.FindControl<Button>(name)!;
                    Assert.False(button.IsDefault);
                    Assert.DoesNotContain("accent", button.Classes);
                }
                Assert.Equal(CrashReporting.PrivacyNotice, dialog.FindControl<HyperlinkButton>("PrivacyNotice")!.NavigateUri!.ToString());
            }
            finally
            {
                dialog.Close();
            }
            return Task.CompletedTask;
        }, CancellationToken.None);
    }
}

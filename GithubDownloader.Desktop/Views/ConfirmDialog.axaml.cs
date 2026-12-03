using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GithubDownloader.Desktop.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    internal ConfirmDialog(string question, string details, string confirmText) : this()
    {
        Title = question;
        Question.Text = question;
        Details.Text = details;
        ConfirmButton.Content = confirmText;
    }

    /// <summary>Shows a modal yes/no question; returns true only if the confirm button was clicked.</summary>
    internal static async Task<bool> ShowAsync(Window owner, string question, string details, string confirmText) =>
        await new ConfirmDialog(question, details, confirmText).ShowDialog<bool?>(owner) == true;

    private void Cancel_OnClick(object? sender, RoutedEventArgs e) => Close(false);

    private void Confirm_OnClick(object? sender, RoutedEventArgs e) => Close(true);
}

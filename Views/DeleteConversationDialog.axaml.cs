using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

/// <summary>"Delete this conversation?" Keep it is the safe choice: it has the focus, and Esc means keep.</summary>
public partial class DeleteConversationDialog : Window
{
    public DeleteConversationDialog() : this("") { }

    public DeleteConversationDialog(string title)
    {
        InitializeComponent();
        TitleText.Text = string.IsNullOrWhiteSpace(title) ? "This conversation has no title yet." : $"“{title.Trim()}”";
        Opened += (_, _) => KeepBtn.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(false); }
        };
    }

    private void KeepBtn_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void DeleteBtn_Click(object? sender, RoutedEventArgs e) => Close(true);
}

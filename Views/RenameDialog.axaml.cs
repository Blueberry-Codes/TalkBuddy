using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Input;

namespace TalkBuddy.Views;

public partial class RenameDialog : Window
{
    public string NewTitle => TitleBox.Text ?? "";

    public RenameDialog(string currentTitle)
    {
        InitializeComponent();
        TitleBox.Text = currentTitle;
        Opened += (_, _) =>
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        };
    }

    private void OkBtn_Click(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void CancelBtn_Click(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private void TitleBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)  { Close(true);  e.Handled = true; }
        if (e.Key == Key.Escape) { Close(false); e.Handled = true; }
    }
}
using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy");
        DataPathLabel.Text = $"Data stored in:\n{dataDir}";
    }

    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close();
}

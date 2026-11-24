using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Helpers;

namespace TalkBuddy.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy");
        DataPathLabel.Text = dataDir;
        var v = typeof(AboutWindow).Assembly.GetName().Version;
        if (v is not null) VersionLabel.Text = $"Version {v.Major}.{v.Minor}.{v.Build}";
        AboutOrb.Animate = Motion.Enabled;
        Opened += (_, _) => _ = Motion.Kindle(AboutOrb, 900);
    }

    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close();
}

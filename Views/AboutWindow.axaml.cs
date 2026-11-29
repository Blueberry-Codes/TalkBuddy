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

    /// <summary>The notices file that travels next to TalkBuddy.exe, opened in the usual text viewer.</summary>
    internal static string NoticesPath =>
        Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");

    private void LicencesBtn_Click(object? sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(NoticesPath) { UseShellExecute = true }); }
        catch { LicencesBtn.Content = "Licences: see THIRD-PARTY-NOTICES.txt next to TalkBuddy"; }
    }
}

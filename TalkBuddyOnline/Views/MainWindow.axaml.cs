using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddyOnline.Models;

namespace TalkBuddyOnline.Views;

public partial class MainWindow : Window
{
    private SharedSettings _settings;

    public MainWindow()
    {
        InitializeComponent();
        _settings = SharedSettings.Load();

        var appData      = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var settingsPath = Path.Combine(appData, "TalkBuddy", "settings.json");
        SettingsPathLabel.Text = settingsPath;
        ModelsFolderLabel.Text = string.IsNullOrWhiteSpace(_settings.ModelsFolder)
            ? "→ (not configured — set in TalkBuddy → Settings)"
            : $"→ {_settings.ModelsFolder}";

        Activated += (_, _) =>
        {
            var s = SharedSettings.Load();
            App.ApplyTheme(s.ThemeName);
        };
    }

    private async void ModelDownloaderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new ModelDownloaderWindow();
        await win.ShowDialog<bool?>(this);
    }

    private async void BrowseModelsBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new ModelBrowserWindow();
        await win.ShowDialog<bool?>(this);
    }

    private async void OllamaSetupBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new OllamaSetupWindow();
        await win.ShowDialog<bool?>(this);
    }

    private async void LlamaCppSetupBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new LlamaCppSetupWindow();
        await win.ShowDialog<bool?>(this);
    }
}

using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

public partial class PromptHistoryWindow : Window
{
    private readonly AppSettings _settings;

    public PromptHistoryWindow()
    {
        InitializeComponent();
        _settings = new AppSettings();
    }

    public PromptHistoryWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        LoadHistory();
    }

    private void LoadHistory()
    {
        HistoryList.Items.Clear();
        foreach (var entry in _settings.PromptHistory)
            HistoryList.Items.Add(entry);

        var count       = _settings.PromptHistory.Count;
        CountLabel.Text = count == 0
            ? "Nothing yet."
            : $"{count} recent prompt{(count == 1 ? "" : "s")}. Double-click one to use it again.";
        EmptyLabel.IsVisible  = count == 0;
        ClearAllBtn.IsEnabled = count > 0;

        UsePromptBtn.IsEnabled = false;
        SaveToLibBtn.IsEnabled = false;
        SaveLibPanel.IsVisible = false;
        ClearConfirmPanel.IsVisible = false;
    }

    private void HistoryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var has            = HistoryList.SelectedItem != null;
        UsePromptBtn.IsEnabled = has;
        SaveToLibBtn.IsEnabled = has;
    }

    private void HistoryList_DoubleTapped(object? sender, TappedEventArgs e)
        => UseSelected();

    private void UsePromptBtn_Click(object? sender, RoutedEventArgs e)
        => UseSelected();

    private void UseSelected()
    {
        if (HistoryList.SelectedItem is PromptHistoryEntry entry)
            Close(entry);
    }

    // Clearing can't be undone, so it asks first, inline.
    private void ClearAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        var count = _settings.PromptHistory.Count;
        if (count == 0) return;
        SaveLibPanel.IsVisible = false;
        ClearConfirmText.Text = $"Clear {(count == 1 ? "this prompt" : $"all {count} prompts")} from your history? Your library keeps its own.";
        ClearConfirmPanel.IsVisible = true;
    }

    private void CancelClearBtn_Click(object? sender, RoutedEventArgs e) => ClearConfirmPanel.IsVisible = false;

    private void ConfirmClearBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.PromptHistory.Clear();
        _settings.Save();
        LoadHistory();
    }

    private void SaveToLibBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not PromptHistoryEntry entry) return;
        LibNameBox.Text        = entry.Prompt.Length > 50 ? entry.Prompt[..50] : entry.Prompt;
        ClearConfirmPanel.IsVisible = false;
        SaveLibPanel.IsVisible = true;
        LibNameBox.Focus();
        LibNameBox.SelectAll();
    }

    private void ConfirmSaveLibBtn_Click(object? sender, RoutedEventArgs e)
    {
        var name  = LibNameBox.Text?.Trim() ?? "";
        if (HistoryList.SelectedItem is not PromptHistoryEntry entry) return;
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(entry.Prompt)) return;

        _settings.PromptLibrary.Add(new PromptLibraryEntry
        {
            Name           = name,
            Prompt         = entry.Prompt,
            NegativePrompt = entry.NegativePrompt
        });
        _settings.Save();
        SaveLibPanel.IsVisible = false;
    }

    private void CancelSaveLibBtn_Click(object? sender, RoutedEventArgs e)
        => SaveLibPanel.IsVisible = false;

    private void OpenGensFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = string.IsNullOrEmpty(_settings.GenerationsFolder)
            ? Path.Combine(
                  Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                  "TalkBuddy", "Generations")
            : _settings.GenerationsFolder;
        Directory.CreateDirectory(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName        = folder,
            UseShellExecute = true
        });
    }
}

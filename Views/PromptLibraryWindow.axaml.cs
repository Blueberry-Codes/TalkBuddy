using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

public partial class PromptLibraryWindow : Window
{
    private readonly AppSettings _settings;

    public PromptLibraryWindow()
    {
        InitializeComponent();
        _settings = new AppSettings();
    }

    public PromptLibraryWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        LoadLibrary();
    }

    private void LoadLibrary(string? reSelectName = null)
    {
        LibraryList.Items.Clear();
        var sorted = _settings.PromptLibrary
            .OrderByDescending(e => e.IsFavorite)
            .ThenBy(e => e.Name)
            .ToList();
        foreach (var e in sorted)
            LibraryList.Items.Add(e);

        var count       = _settings.PromptLibrary.Count;
        CountLabel.Text = count == 0
            ? "No saved prompts"
            : $"{count} saved prompt{(count == 1 ? "" : "s")}";
        EmptyLabel.IsVisible = count == 0;

        UseBtn.IsEnabled    = false;
        DeleteBtn.IsEnabled = false;
        FavBtn.IsEnabled    = false;
        UpdatePreview(null);

        if (reSelectName != null)
        {
            var item = LibraryList.Items.Cast<PromptLibraryEntry>()
                           .FirstOrDefault(e => e.Name == reSelectName);
            if (item != null) LibraryList.SelectedItem = item;
        }
    }

    private void UpdatePreview(PromptLibraryEntry? entry)
    {
        PreviewPrompt.Text         = entry?.Prompt ?? "Select a prompt from the list above.";
        PreviewNegPrompt.Text      = entry?.NegativePrompt ?? "";
        var hasNeg                 = !string.IsNullOrEmpty(entry?.NegativePrompt);
        NegLabel.IsVisible         = hasNeg;
        PreviewNegPrompt.IsVisible = hasNeg;
    }

    private void LibraryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var entry           = LibraryList.SelectedItem as PromptLibraryEntry;
        var has             = entry != null;
        UseBtn.IsEnabled    = has;
        DeleteBtn.IsEnabled = has;
        FavBtn.IsEnabled    = has;
        FavBtn.Content      = has && entry!.IsFavorite ? "⭐ Unfavorite" : "☆ Favorite";
        UpdatePreview(entry);
    }

    private void LibraryList_DoubleTapped(object? sender, TappedEventArgs e)
        => UseSelected();

    private void UseBtn_Click(object? sender, RoutedEventArgs e)
        => UseSelected();

    private void UseSelected()
    {
        if (LibraryList.SelectedItem is PromptLibraryEntry entry)
            Close(entry);
    }

    private void DeleteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not PromptLibraryEntry entry) return;
        _settings.PromptLibrary.Remove(entry);
        _settings.Save();
        LoadLibrary();
    }

    private void FavBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not PromptLibraryEntry entry) return;
        entry.IsFavorite = !entry.IsFavorite;
        _settings.Save();
        LoadLibrary(entry.Name);
    }
}

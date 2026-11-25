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
            ? "Nothing saved yet."
            : $"{count} saved prompt{(count == 1 ? "" : "s")}, favorites first. Double-click one to use it.";
        EmptyLabel.IsVisible = count == 0;
        DeleteConfirmPanel.IsVisible = false;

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
        PreviewPrompt.Text         = entry?.Prompt ?? "Choose a prompt above to see it in full.";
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
        FavText.Text        = has && entry!.IsFavorite ? "Unfavorite" : "Favorite";
        DeleteConfirmPanel.IsVisible = false;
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

    // Deleting can't be undone, so it asks first, inline.
    private void DeleteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not PromptLibraryEntry entry) return;
        DeleteConfirmText.Text = $"Delete “{entry.Name}” from your library?";
        DeleteConfirmPanel.IsVisible = true;
    }

    private void CancelDeleteBtn_Click(object? sender, RoutedEventArgs e) => DeleteConfirmPanel.IsVisible = false;

    private void ConfirmDeleteBtn_Click(object? sender, RoutedEventArgs e)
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

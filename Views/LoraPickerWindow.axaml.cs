using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

// Per-item ViewModel for the styles (LoRA) list: a POCO, no INPC needed (values are read on Apply,
// and the list is rebuilt when a star changes)
public class LoraPickerItemVM
{
    public string FileName    { get; set; } = "";
    public bool   IsSelected  { get; set; }
    public bool   IsFavorite  { get; set; }
    public string WeightText  { get; set; } = "1.0";

    public string DisplayName => Path.GetFileNameWithoutExtension(FileName);

    public float Multiplier
    {
        get => float.TryParse(WeightText, System.Globalization.NumberStyles.Float,
                              System.Globalization.CultureInfo.InvariantCulture, out var f)
               ? Math.Clamp(f, 0f, 2f) : 1f;
    }
}

public partial class LoraPickerWindow : Window
{
    private readonly AppSettings _settings;

    // Parameterless constructor required by Avalonia AXAML compiler
    public LoraPickerWindow()
    {
        InitializeComponent();
        _settings = new AppSettings();
    }

    public LoraPickerWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        LoadLoraList();
    }

    private void LoadLoraList()
    {
        var folder = _settings.LoraModelsFolder;

        FolderLabel.Text = string.IsNullOrEmpty(folder)
            ? "No styles folder yet. Choose one in Settings, Pictures, Extras (optional)."
            : $"From {folder}";

        var files = new List<string>();
        if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
        {
            files.AddRange(Directory.GetFiles(folder, "*.safetensors")
                .Concat(Directory.GetFiles(folder, "*.ckpt"))
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        }

        var items = files.Select(file =>
        {
            var prev    = _settings.ActiveLoras.FirstOrDefault(l =>
                              string.Equals(l.FileName, file, StringComparison.OrdinalIgnoreCase));
            var weight  = prev?.Multiplier ?? 1.0f;
            var isFav   = _settings.FavoriteLoraFiles.Contains(file, StringComparer.OrdinalIgnoreCase);

            return new LoraPickerItemVM
            {
                FileName   = file,
                IsSelected = prev != null,
                IsFavorite = isFav,
                WeightText = weight.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
            };
        });

        // Favorites pinned to top, then alphabetical within each group
        var sorted = items
            .OrderByDescending(i => i.IsFavorite)
            .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LoraList.Items.Clear();
        foreach (var item in sorted)
            LoraList.Items.Add(item);

        EmptyLabel.IsVisible = files.Count == 0;
        UpdateSelectionInfo();
    }

    // ── List events ───────────────────────────────────────────────────────

    private void LoraCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
        => UpdateSelectionInfo();

    private void WeightBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.Tag is LoraPickerItemVM vm)
            vm.WeightText = tb.Text ?? "1.0";
    }

    private void FavBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not LoraPickerItemVM vm) return;

        vm.IsFavorite = !vm.IsFavorite;

        _settings.FavoriteLoraFiles.RemoveAll(f => f.Equals(vm.FileName, StringComparison.OrdinalIgnoreCase));
        if (vm.IsFavorite)
            _settings.FavoriteLoraFiles.Add(vm.FileName);

        _settings.Save();

        // Re-sort list so the new favorite floats to the top
        var current = LoraList.Items.Cast<LoraPickerItemVM>().ToList();
        var sorted  = current
            .OrderByDescending(i => i.IsFavorite)
            .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LoraList.Items.Clear();
        foreach (var item in sorted)
            LoraList.Items.Add(item);

        UpdateSelectionInfo();
    }

    private void UpdateSelectionInfo()
    {
        var count           = LoraList.Items.Cast<LoraPickerItemVM>().Count(i => i.IsSelected);
        var favCount        = LoraList.Items.Cast<LoraPickerItemVM>().Count(i => i.IsFavorite);
        SelectionInfo.Text  = count == 0 ? "No styles chosen" : $"{count} style{(count == 1 ? "" : "s")} chosen";
        CountLabel.Text     = count > 0 ? $"{count} in use" : favCount > 0 ? $"{favCount} favorite{(favCount == 1 ? "" : "s")}" : "";
    }

    // ── Browse to add ─────────────────────────────────────────────────────

    private async void BrowseLoraBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = _settings.LoraModelsFolder;
        if (string.IsNullOrEmpty(folder))
        {
            FolderLabel.Text = "Choose a styles folder first: Settings, Pictures, Extras (optional).";
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Choose a style (LoRA) file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Style files (LoRA)") { Patterns = ["*.safetensors", "*.ckpt"] },
                new FilePickerFileType("All files")   { Patterns = ["*.*"] }
            ]
        });

        if (files.Count == 0) return;

        var sourcePath = files[0].TryGetLocalPath();
        if (sourcePath == null) return;

        var fileName = Path.GetFileName(sourcePath) ?? "";
        if (string.IsNullOrEmpty(fileName)) return;
        var destPath = Path.Combine(folder, fileName);

        if (!string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(destPath))
            {
                FolderLabel.Text = $"{fileName} is already in your styles folder, and now chosen.";
            }
            else
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    FolderLabel.Text = $"Copying {fileName}…";
                    await System.Threading.Tasks.Task.Run(() => File.Copy(sourcePath, destPath));
                    FolderLabel.Text = $"Copied {fileName} into your styles folder, and chose it.";
                }
                catch (Exception ex)
                {
                    FolderLabel.Text = $"Couldn't copy it: {ex.Message}";
                    return;
                }
            }
        }

        var isFav    = _settings.FavoriteLoraFiles.Contains(fileName, StringComparer.OrdinalIgnoreCase);
        var existing = LoraList.Items.Cast<LoraPickerItemVM>()
            .FirstOrDefault(i => string.Equals(i.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        if (existing == null)
        {
            var item = new LoraPickerItemVM { FileName = fileName, IsSelected = true, IsFavorite = isFav, WeightText = "1.0" };
            // Insert in sorted position: favorites first, then alpha
            var allItems = LoraList.Items.Cast<LoraPickerItemVM>().Append(item)
                .OrderByDescending(i => i.IsFavorite)
                .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            LoraList.Items.Clear();
            foreach (var it in allItems) LoraList.Items.Add(it);
            EmptyLabel.IsVisible = false;
        }
        else
        {
            existing.IsSelected = true;
        }

        UpdateSelectionInfo();
    }

    private void DeselectAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var obj in LoraList.Items)
            if (obj is LoraPickerItemVM item) item.IsSelected = false;

        // Refresh list to reflect unchecked state
        var items = LoraList.Items.Cast<LoraPickerItemVM>().ToList();
        LoraList.Items.Clear();
        foreach (var item in items)
            LoraList.Items.Add(item);

        UpdateSelectionInfo();
    }

    // ── Dialog result ─────────────────────────────────────────────────────

    private void ApplyBtn_Click(object? sender, RoutedEventArgs e)
    {
        var selected = LoraList.Items.Cast<LoraPickerItemVM>()
            .Where(i => i.IsSelected)
            .Select(i => new LoraSelection { FileName = i.FileName, Multiplier = i.Multiplier })
            .ToList();
        Close(selected);
    }

    private void CancelBtn_Click(object? sender, RoutedEventArgs e)
        => Close(null);
}

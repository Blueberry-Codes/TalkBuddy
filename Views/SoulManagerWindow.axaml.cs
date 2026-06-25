using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class SoulManagerWindow : Window
{
    private readonly string       _soulsDir;
    private readonly List<string> _favorites;
    private readonly List<string> _lockedSouls;
    private readonly Action       _onSave;

    private static readonly string[] _builtInFiles = ["default"];

    private sealed class SoulManagerItem
    {
        public SoulPreset Soul         { get; }
        public bool       IsBuiltIn    { get; }
        public bool       IsUserLocked { get; set; }
        public bool       IsLocked     => IsBuiltIn || IsUserLocked;
        public bool       IsFavorite   { get; set; }
        public string     DisplayName  => Soul.Name + (IsLocked ? "  🔒" : "");
        public string     FavStar      => IsFavorite ? "⭐" : "☆";
        public string     LockIcon     => IsBuiltIn ? "🔒" : (IsUserLocked ? "🔒" : "🔓");

        public SoulManagerItem(SoulPreset soul, bool isBuiltIn, bool isFavorite, bool isUserLocked)
        {
            Soul         = soul;
            IsBuiltIn    = isBuiltIn;
            IsFavorite   = isFavorite;
            IsUserLocked = isUserLocked;
        }
    }

    private readonly List<SoulManagerItem> _allItems = [];
    private SoulManagerItem? _selected;
    private bool _isNew;

    public SoulManagerWindow()
    {
        InitializeComponent();
        _soulsDir    = "";
        _favorites   = [];
        _lockedSouls = [];
        _onSave      = () => { };
    }

    public SoulManagerWindow(string soulsDir, List<string> favorites, List<string> lockedSouls, Action onSave)
    {
        InitializeComponent();
        _soulsDir    = soulsDir;
        _favorites   = favorites;
        _lockedSouls = lockedSouls;
        _onSave      = onSave;
    }

    private void Window_Opened(object? sender, EventArgs e) => RefreshList(null);

    // ── List ─────────────────────────────────────────────────────────────────

    private void RefreshList(string? selectName)
    {
        _allItems.Clear();

        if (Directory.Exists(_soulsDir))
        {
            var souls = new SoulManager();
            souls.LoadFromDirectory(_soulsDir);
            var favSet = new HashSet<string>(_favorites, StringComparer.OrdinalIgnoreCase);

            var lockedSet = new HashSet<string>(_lockedSouls, StringComparer.OrdinalIgnoreCase);
            foreach (var soul in souls.Souls)
            {
                var stem       = Path.GetFileNameWithoutExtension(soul.FilePath ?? "");
                var builtIn    = _builtInFiles.Contains(stem, StringComparer.OrdinalIgnoreCase);
                var isFav      = favSet.Contains(soul.Name);
                var userLocked = lockedSet.Contains(soul.Name);
                _allItems.Add(new SoulManagerItem(soul, builtIn, isFav, userLocked));
            }
        }

        ApplyFilter(ListSearch.Text ?? "");

        var idx = selectName is null ? 0
            : _allItems.FindIndex(i => i.Soul.Name.Equals(selectName, StringComparison.OrdinalIgnoreCase));

        if (SoulList.Items.Count > 0)
            SoulList.SelectedIndex = Math.Max(0, idx);
        else
            ClearForm();
    }

    private void ApplyFilter(string term)
    {
        SoulList.Items.Clear();

        var filtered = string.IsNullOrEmpty(term)
            ? _allItems
            : _allItems.Where(i => i.Soul.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   i.Soul.Description.Contains(term, StringComparison.OrdinalIgnoreCase));

        // Favorites first
        var ordered = filtered
            .OrderByDescending(i => i.IsFavorite)
            .ThenBy(i => i.Soul.Name);

        foreach (var item in ordered)
            SoulList.Items.Add(item);
    }

    private void ListSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var selName = _selected?.Soul.Name;
        ApplyFilter(ListSearch.Text ?? "");
        if (selName != null)
        {
            var match = SoulList.Items.Cast<SoulManagerItem>().FirstOrDefault(i => i.Soul.Name == selName);
            if (match != null) SoulList.SelectedItem = match;
        }
        else if (SoulList.Items.Count > 0)
        {
            SoulList.SelectedIndex = 0;
        }
    }

    private void SoulList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SoulList.SelectedItem is not SoulManagerItem item) { ClearForm(); return; }

        _selected = item;
        _isNew    = false;

        DeleteBtn.IsEnabled    = !item.IsLocked;
        SetActiveBtn.IsEnabled = true;
        FormStatus.Text = item.IsBuiltIn    ? "🔒 Built-in soul — changes will save as a copy."
                        : item.IsUserLocked ? "🔒 Locked — unlock to enable deletion."
                        : "";

        try
        {
            var text = File.ReadAllText(item.Soul.FilePath);
            ParseIntoForm(text);
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Error reading file: {ex.Message}";
        }
    }

    private void ParseIntoForm(string text)
    {
        if (!text.TrimStart().StartsWith("---")) { PromptBox.Text = text; return; }
        var end = text.IndexOf("\n---", 3);
        if (end < 0) { PromptBox.Text = text; return; }

        var frontmatter = text[3..end].Trim();
        var body        = text[(end + 4)..].TrimStart('\r', '\n');
        var fields      = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in frontmatter.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            fields[line[..colon].Trim()] = line[(colon + 1)..].Trim().Trim('"');
        }

        NameBox.Text   = fields.GetValueOrDefault("name", "");
        DescBox.Text   = fields.GetValueOrDefault("description", "");
        AuthorBox.Text = fields.GetValueOrDefault("author", "");
        PromptBox.Text = body;
    }

    private void ClearForm()
    {
        _selected              = null;
        NameBox.Text           = "";
        DescBox.Text           = "";
        AuthorBox.Text         = "";
        PromptBox.Text         = "";
        FormStatus.Text        = "";
        DeleteBtn.IsEnabled    = false;
        SetActiveBtn.IsEnabled = false;
    }

    // ── FavStar inline button ────────────────────────────────────────────────

    private void FavStarBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        if (btn.DataContext is not SoulManagerItem item) return;

        item.IsFavorite = !item.IsFavorite;
        if (item.IsFavorite)
            _favorites.Insert(0, item.Soul.Name);
        else
            _favorites.Remove(item.Soul.Name);

        _onSave();
        RefreshListKeepSelection();
    }

    private void LockBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        if (btn.DataContext is not SoulManagerItem item) return;
        if (item.IsBuiltIn) return;

        item.IsUserLocked = !item.IsUserLocked;
        if (item.IsUserLocked)
            _lockedSouls.Add(item.Soul.Name);
        else
            _lockedSouls.Remove(item.Soul.Name);

        _onSave();

        // Update the form status and delete button for currently selected item
        if (_selected?.Soul.Name == item.Soul.Name)
        {
            DeleteBtn.IsEnabled = !item.IsLocked;
            FormStatus.Text = item.IsUserLocked ? "🔒 Locked — unlock to enable deletion." : "";
        }

        RefreshListKeepSelection();
    }

    private void RefreshListKeepSelection()
    {
        var selName = _selected?.Soul.Name;
        ApplyFilter(ListSearch.Text ?? "");
        if (selName != null)
        {
            var match = SoulList.Items.Cast<SoulManagerItem>().FirstOrDefault(i => i.Soul.Name == selName);
            if (match != null) SoulList.SelectedItem = match;
        }
    }

    // ── New / Delete / Save ──────────────────────────────────────────────────

    private void NewBtn_Click(object? sender, RoutedEventArgs e)
    {
        _isNew    = true;
        _selected = null;
        SoulList.SelectedIndex    = -1;
        NameBox.Text              = "";
        DescBox.Text              = "A custom soul personality";
        AuthorBox.Text            = "Blueberry";
        PromptBox.Text            = "You are a helpful assistant.";
        FormStatus.Text           = "Fill in the form and click Save to create.";
        DeleteBtn.IsEnabled       = false;
        SetActiveBtn.IsEnabled    = false;
        NameBox.Focus();
    }

    private void DeleteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || _selected.IsLocked) return;
        try
        {
            File.Delete(_selected.Soul.FilePath);
            var name = _selected.Soul.Name;
            _favorites.Remove(name);
            _onSave();
            RefreshList(null);
            FormStatus.Text = $"Deleted: {name}";
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Delete failed: {ex.Message}";
        }
    }

    private void SaveBtn_Click(object? sender, RoutedEventArgs e)
    {
        var name   = NameBox.Text?.Trim() ?? "";
        var desc   = DescBox.Text?.Trim() ?? "";
        var author = AuthorBox.Text?.Trim() ?? "";
        var body   = PromptBox.Text?.TrimEnd() ?? "";

        if (string.IsNullOrEmpty(name)) { FormStatus.Text = "Name is required."; return; }

        string destPath;

        if (_isNew || _selected is null || _selected.IsBuiltIn)  // built-in only = save as copy
        {
            var safeStem  = AppHelpers.ToSafeStem(name);
            var candidate = Path.Combine(_soulsDir, safeStem + ".md");
            if (File.Exists(candidate))
            {
                candidate = Path.Combine(_soulsDir, safeStem + "_custom.md");
                if (File.Exists(candidate)) { FormStatus.Text = $"A soul named '{name}' already exists."; return; }
            }
            destPath = candidate;
        }
        else
        {
            destPath = _selected.Soul.FilePath;
        }

        try
        {
            Directory.CreateDirectory(_soulsDir);
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine($"name: \"{name}\"");
            if (!string.IsNullOrEmpty(desc))   sb.AppendLine($"description: \"{desc}\"");
            if (!string.IsNullOrEmpty(author)) sb.AppendLine($"author: \"{author}\"");
            sb.AppendLine("version: \"1.0\"");
            sb.AppendLine("---");
            sb.AppendLine(body);

            File.WriteAllText(destPath, sb.ToString(), Encoding.UTF8);
            FormStatus.Text = $"✅ Saved: {name}";
            _isNew = false;
            RefreshList(name);
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Save failed: {ex.Message}";
        }
    }

    // ── Import ───────────────────────────────────────────────────────────────

    private async void ImportBtn_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title          = "Import Soul File",
            AllowMultiple  = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Soul markdown files") { Patterns = ["*.md"] },
                new FilePickerFileType("All files")           { Patterns = ["*.*"] }
            ]
        });

        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (path is null) return;

        try
        {
            var content  = await File.ReadAllTextAsync(path);
            var fileName = Path.GetFileName(path);
            ImportContent(content, fileName);
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Error reading file: {ex.Message}";
        }
    }

    private void ImportContent(string content, string originalFileName)
    {
        if (!content.TrimStart().StartsWith("---"))
        {
            FormStatus.Text = "Not a valid soul file — missing YAML frontmatter (---).";
            return;
        }

        var nameMatch = Regex.Match(content, @"^name:\s*""?(.+?)""?\s*$", RegexOptions.Multiline);
        if (!nameMatch.Success) { FormStatus.Text = "Missing 'name:' field in frontmatter."; return; }

        Directory.CreateDirectory(_soulsDir);
        var safeName = Regex.Replace(Path.GetFileNameWithoutExtension(originalFileName), @"[^\w\-]", "_") + ".md";
        var destPath = Path.Combine(_soulsDir, safeName);

        if (File.Exists(destPath))
        {
            FormStatus.Text = $"A soul file named '{safeName}' already exists.";
            return;
        }

        File.WriteAllText(destPath, content);
        FormStatus.Text = $"✅ Imported: {nameMatch.Groups[1].Value}";
        RefreshList(nameMatch.Groups[1].Value);
    }

    // ── Footer ───────────────────────────────────────────────────────────────

    private void SetActiveBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        Close(_selected.Soul);
    }

    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close(null);
}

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
    // (oldName, newName). newName == null means the soul was deleted.
    private readonly Action<string, string?>? _onRenamed;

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

    // True while the list is rebuilt or reselected from code, so SelectionChanged does not
    // clear or reload the form.
    private bool _suppressSelection;

    // Snapshot of the form as loaded; the form is "dirty" when it differs.
    private string _cleanSnapshot = "";

    public SoulManagerWindow()
    {
        InitializeComponent();
        _soulsDir    = "";
        _favorites   = [];
        _lockedSouls = [];
        _onSave      = () => { };
    }

    public SoulManagerWindow(string soulsDir, List<string> favorites, List<string> lockedSouls, Action onSave,
                             Action<string, string?>? onRenamed = null)
    {
        InitializeComponent();
        _soulsDir    = soulsDir;
        _favorites   = favorites;
        _lockedSouls = lockedSouls;
        _onSave      = onSave;
        _onRenamed   = onRenamed;
    }

    private void Window_Opened(object? sender, EventArgs e) => RefreshList(null);

    // ── Dirty tracking ───────────────────────────────────────────────────────

    private string FormKey()
        => string.Join("\u001f", NameBox.Text ?? "", DescBox.Text ?? "", AuthorBox.Text ?? "", PromptBox.Text ?? "");

    private void MarkClean() => _cleanSnapshot = FormKey();

    private bool IsDirty() => FormKey() != _cleanSnapshot;

    private async Task<bool> ConfirmDiscardAsync()
    {
        var yes = new Button { Content = "Discard", MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        var no  = new Button { Content = "Keep editing", MinWidth = 110, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        if (this.TryFindResource("AccentBtn", ActualThemeVariant, out var accent) && accent is Avalonia.Styling.ControlTheme at) yes.Theme = at;
        if (this.TryFindResource("DarkBtn", ActualThemeVariant, out var dark) && dark is Avalonia.Styling.ControlTheme dt) no.Theme = dt;

        var dlg = new Window
        {
            Title = "Unsaved changes",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        if (this.TryFindResource("AppBg", ActualThemeVariant, out var bg) && bg is Avalonia.Media.IBrush bgBrush)
            dlg.Background = bgBrush;

        var text = new TextBlock
        {
            Text = "Discard your unsaved changes?",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 14
        };
        if (this.TryFindResource("TextPrimary", ActualThemeVariant, out var fg) && fg is Avalonia.Media.IBrush fgBrush)
            text.Foreground = fgBrush;

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Avalonia.Thickness(0, 16, 0, 0),
            Children = { no, yes }
        };
        yes.Click += (_, _) => dlg.Close(true);
        no.Click  += (_, _) => dlg.Close(false);
        dlg.Content = new StackPanel { Margin = new Avalonia.Thickness(20), Children = { text, buttons } };

        return await dlg.ShowDialog<bool>(this);
    }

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
                var builtIn    = SoulManager.IsBuiltInStem(stem);
                var isFav      = favSet.Contains(soul.Name);
                var userLocked = lockedSet.Contains(soul.Name);
                _allItems.Add(new SoulManagerItem(soul, builtIn, isFav, userLocked));
            }
        }

        ApplyFilter(ListSearch.Text ?? "");

        SoulManagerItem? target = null;
        if (selectName is not null)
        {
            target = _allItems.FirstOrDefault(i => i.Soul.Name.Equals(selectName, StringComparison.OrdinalIgnoreCase));
            // Hidden by the search filter: clear the filter so the saved soul is visible.
            if (target is not null && !SoulList.Items.Contains(target))
            {
                _suppressSelection = true;
                try { ListSearch.Text = ""; } finally { _suppressSelection = false; }
                ApplyFilter("");
            }
        }
        target ??= SoulList.Items.OfType<SoulManagerItem>().FirstOrDefault();

        if (target is null) { ClearForm(); return; }

        _suppressSelection = true;
        try { SoulList.SelectedItem = target; } finally { _suppressSelection = false; }
        LoadItem(target);
    }

    private void ApplyFilter(string term)
    {
        var wasSuppressed = _suppressSelection;
        _suppressSelection = true;
        try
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
        finally { _suppressSelection = wasSuppressed; }
    }

    // Rebuilds the visible list and re-highlights the current selection without touching the form.
    private void RebuildListKeepForm()
    {
        ApplyFilter(ListSearch.Text ?? "");
        _suppressSelection = true;
        try
        {
            if (!_isNew && _selected is not null && SoulList.Items.Contains(_selected))
                SoulList.SelectedItem = _selected;
        }
        finally { _suppressSelection = false; }
    }

    private void ListSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_suppressSelection) return;
        RebuildListKeepForm();
    }

    private async void SoulList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (SoulList.SelectedItem is not SoulManagerItem item) return;   // never wipe the form on a cleared selection
        if (!_isNew && ReferenceEquals(item, _selected)) return;

        if (IsDirty() && !await ConfirmDiscardAsync())
        {
            // Put the highlight back on whatever the form is still showing.
            _suppressSelection = true;
            try
            {
                if (!_isNew && _selected is not null && SoulList.Items.Contains(_selected))
                    SoulList.SelectedItem = _selected;
                else
                    SoulList.SelectedItem = null;
            }
            finally { _suppressSelection = false; }
            return;
        }

        LoadItem(item);
    }

    private void LoadItem(SoulManagerItem item)
    {
        _selected = item;
        _isNew    = false;

        DeleteBtn.IsEnabled    = !item.IsLocked;
        SetActiveBtn.IsEnabled = true;
        FormStatus.Text = item.IsBuiltIn    ? "🔒 Built-in soul: changes will save as a copy."
                        : item.IsUserLocked ? "🔒 Locked: unlock to enable deletion."
                        : "";

        try
        {
            var text = File.ReadAllText(item.Soul.FilePath);
            ParseIntoForm(text, item.Soul.Name);
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Error reading file: {ex.Message}";
        }
        MarkClean();
    }

    private void ParseIntoForm(string text, string fallbackName)
    {
        var parsed = SoulManager.ParseText(text);
        if (parsed is null)
        {
            NameBox.Text   = fallbackName;
            DescBox.Text   = "";
            AuthorBox.Text = "";
            PromptBox.Text = text;
            return;
        }

        NameBox.Text   = string.IsNullOrEmpty(parsed.Name) ? fallbackName : parsed.Name;
        DescBox.Text   = parsed.Description;
        AuthorBox.Text = parsed.Author;
        PromptBox.Text = parsed.SystemPrompt;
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
        MarkClean();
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
        RebuildListKeepForm();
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
        if (!_isNew && _selected is not null && ReferenceEquals(_selected, item))
        {
            DeleteBtn.IsEnabled = !item.IsLocked;
            FormStatus.Text = item.IsUserLocked ? "🔒 Locked: unlock to enable deletion." : "";
        }

        RebuildListKeepForm();
    }

    // ── New / Delete / Save ──────────────────────────────────────────────────

    private async void NewBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (IsDirty() && !await ConfirmDiscardAsync()) return;

        _isNew    = true;
        _selected = null;
        _suppressSelection = true;
        try { SoulList.SelectedIndex = -1; } finally { _suppressSelection = false; }
        NameBox.Text              = "";
        DescBox.Text              = "A custom soul personality";
        AuthorBox.Text            = "Blueberry";
        PromptBox.Text            = "You are a helpful assistant.";
        FormStatus.Text           = "Fill in the form and click Save to create.";
        DeleteBtn.IsEnabled       = false;
        SetActiveBtn.IsEnabled    = false;
        MarkClean();
        NameBox.Focus();
    }

    private void DeleteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || _selected.IsLocked) return;
        try
        {
            File.Delete(_selected.Soul.FilePath);
            var name = _selected.Soul.Name;
            _favorites.RemoveAll(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
            _lockedSouls.RemoveAll(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
            _onRenamed?.Invoke(name, null);
            _onSave();
            MarkClean();   // the deleted soul's form contents are not "unsaved work"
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

        var editing = (!_isNew && _selected is not null && !_selected.IsBuiltIn) ? _selected : null;
        var oldName = editing?.Soul.Name;

        // Saving a built-in soul under its own name makes a copy, so give the copy a distinct name.
        if (editing is null && _selected is { IsBuiltIn: true } builtIn && !_isNew
            && name.Equals(builtIn.Soul.Name, StringComparison.OrdinalIgnoreCase))
        {
            var candidateName = $"{name} (custom)";
            for (var n = 2; _allItems.Any(i => i.Soul.Name.Equals(candidateName, StringComparison.OrdinalIgnoreCase)); n++)
                candidateName = $"{name} (custom {n})";
            name = candidateName;
            NameBox.Text = name;
        }

        if (_allItems.Any(i => !ReferenceEquals(i, editing) &&
                               i.Soul.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            FormStatus.Text = $"A soul named '{name}' already exists. Please pick a different name.";
            return;
        }

        string destPath;

        if (editing is null)   // new soul, or a copy of a built-in
        {
            var safeStem = AppHelpers.ToSafeStem(name);
            var stem     = safeStem;
            for (var n = 2; File.Exists(Path.Combine(_soulsDir, stem + ".md")) || SoulManager.IsBuiltInStem(stem); n++)
                stem = $"{safeStem}_{n}";
            destPath = Path.Combine(_soulsDir, stem + ".md");
        }
        else
        {
            destPath = editing.Soul.FilePath;
        }

        try
        {
            Directory.CreateDirectory(_soulsDir);
            File.WriteAllText(destPath, SoulManager.BuildFileText(name, desc, author, "1.0", body), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Save failed: {ex.Message}";
            return;
        }

        // Rename: carry name-keyed settings over to the new name.
        if (oldName is not null && !oldName.Equals(name, StringComparison.Ordinal))
        {
            MigrateName(_favorites, oldName, name);
            MigrateName(_lockedSouls, oldName, name);
            _onRenamed?.Invoke(oldName, name);
            _onSave();
        }

        _isNew = false;
        MarkClean();
        RefreshList(name);
        FormStatus.Text = $"✅ Saved: {name}";
    }

    private static void MigrateName(List<string> list, string oldName, string newName)
    {
        var idx = list.FindIndex(x => x.Equals(oldName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        if (list.Any(x => x.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            list.RemoveAt(idx);
        else
            list[idx] = newName;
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

    private async void ImportContent(string content, string originalFileName)
    {
        if (IsDirty() && !await ConfirmDiscardAsync()) return;

        // Leading whitespace/BOM is the only thing we forgive; the loader needs "---" at char 0.
        var trimmed = content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        var parsed  = SoulManager.ParseText(trimmed);
        if (parsed is null)
        {
            FormStatus.Text = "Not a valid soul file: it needs YAML frontmatter between two --- lines.";
            return;
        }
        if (string.IsNullOrWhiteSpace(parsed.Name)) { FormStatus.Text = "Missing 'name:' field in frontmatter."; return; }

        if (_allItems.Any(i => i.Soul.Name.Equals(parsed.Name, StringComparison.OrdinalIgnoreCase)))
        {
            FormStatus.Text = $"A soul named '{parsed.Name}' already exists.";
            return;
        }

        try
        {
            Directory.CreateDirectory(_soulsDir);
            var stem = AppHelpers.ToSafeStem(Path.GetFileNameWithoutExtension(originalFileName));
            var destPath = Path.Combine(_soulsDir, stem + ".md");
            if (File.Exists(destPath) || SoulManager.IsBuiltInStem(stem))
            {
                FormStatus.Text = $"A soul file named '{stem}.md' already exists.";
                return;
            }

            File.WriteAllText(destPath, trimmed);
            MarkClean();
            RefreshList(parsed.Name);
            FormStatus.Text = $"✅ Imported: {parsed.Name}";
        }
        catch (Exception ex)
        {
            FormStatus.Text = $"Import failed: {ex.Message}";
        }
    }

    // ── Footer ───────────────────────────────────────────────────────────────

    private void SetActiveBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        Close(_selected.Soul);
    }

    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close(null);
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class NotesWindow : Window
{
    private readonly NotesStore _store;
    private NotesStore.Snapshot _snapshot = new("", Array.Empty<NotesStore.Entry>());
    private string _originalText = "";
    private bool _ready;
    private bool _loading;
    private bool _loaded;
    private bool _conflict;
    private bool _discardOnClose;

    public NotesWindow() : this(new NotesStore()) { }

    public NotesWindow(NotesStore store, string? draft = null)
    {
        _store = store;
        InitializeComponent();
        _ready = true;
        ReloadNotes();
        if (draft is not null)
        {
            NoteText.Text = draft;
            if (_loaded) StatusLabel.Text = "Edit this note if you like, then choose Save note.";
        }
        Closing += (_, e) =>
        {
            if (_discardOnClose || !IsDirty) return;
            e.Cancel = true;
            UpdateControls();
            UnsavedPanel.IsVisible = true;
            KeepEditingBtn.Focus();
        };
    }

    /// <summary>
    /// "Remember this" while Memory is already open: starts a new note with the text, unless a
    /// note is being edited (that edit is kept; the caller says so). Returns whether it started.
    /// </summary>
    public bool TryStartDraft(string draft)
    {
        if (IsDirty || !_loaded) return false;
        NotesList.SelectedIndex = -1;
        _originalText = "";
        NoteText.Text = draft;
        StatusLabel.Text = "Edit this note if you like, then choose Save note.";
        UpdateControls();
        NoteText.Focus();
        return true;
    }

    private NotesStore.Entry? Selected => NotesList.SelectedItem as NotesStore.Entry;
    private bool IsDirty => (NoteText.Text ?? "") != _originalText;

    private void ShowSnapshot(NotesStore.Snapshot snapshot, int selection = -1)
    {
        _loading = true;
        _snapshot = snapshot;
        _loaded = true;
        _conflict = false;
        NotesList.ItemsSource = snapshot.Entries;
        NotesList.SelectedIndex = selection;
        _originalText = Selected?.Text ?? "";
        NoteText.Text = _originalText;
        _loading = false;
        EmptyLabel.IsVisible = snapshot.Entries.Count == 0;
        StorageLabel.Text = $"{snapshot.Entries.Count} saved note{(snapshot.Entries.Count == 1 ? "" : "s")} · " +
            $"{snapshot.Content.Length:N0} / {NotesStore.MaxNotesChars:N0} characters used";
        UnsavedPanel.IsVisible = false;
        UpdateControls();
    }

    private void ReloadNotes()
    {
        var draft = IsDirty ? NoteText.Text : null;
        var previous = Selected;
        try
        {
            var snapshot = _store.Load();
            var selection = previous is null ? -1 : snapshot.Entries.ToList().FindIndex(entry => entry == previous);
            if (selection < 0 && previous is not null)
            {
                var matches = snapshot.Entries.Select((entry, index) => (entry, index))
                    .Where(item => item.entry.Text == previous.Text && item.entry.Prefix == previous.Prefix).ToList();
                if (matches.Count == 1) selection = matches[0].index;
            }
            ShowSnapshot(snapshot, selection);
            if (draft is not null) NoteText.Text = draft;
            StatusLabel.Text = draft is null ? ""
                : previous is not null && selection < 0
                    ? "That note changed or was removed. Your draft is kept as a new note."
                    : "Notes reloaded. Your draft is still below.";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Couldn't load your saved notes: {ex.Message}";
            UpdateControls();
        }
    }

    private void UpdateControls()
    {
        if (!_ready || _loading) return;
        var text = NoteText.Text ?? "";
        var normalized = NotesStore.NormalizeText(text);
        int available = NotesStore.AvailableCharacters(_snapshot, Selected);
        var valid = normalized.Length > 0 && normalized.Length <= available;
        EditorHeading.Text = Selected is null ? "New note" : "Edit saved note";
        LengthLabel.Text = $"{normalized.Length:N0} / {available:N0} characters available for this note" +
            (normalized.Length > available ? ". Shorten it or make room in memory to save." : "");
        SaveBtn.IsEnabled = _loaded && IsDirty && valid && !_conflict;
        SaveCloseBtn.IsEnabled = !IsDirty || SaveBtn.IsEnabled;
        DiscardBtn.IsEnabled = IsDirty;
        DeleteBtn.IsEnabled = _loaded && Selected is not null && !IsDirty;
        NotesList.IsEnabled = !IsDirty;
        NewBtn.IsEnabled = _loaded && !IsDirty;
        ReloadBtn.IsEnabled = !IsDirty || _conflict || !_loaded;
    }

    private void NotesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        _originalText = Selected?.Text ?? "";
        NoteText.Text = _originalText;
        StatusLabel.Text = "";
        UpdateControls();
    }

    private void NoteText_TextChanged(object? sender, TextChangedEventArgs e) => UpdateControls();

    private void NewBtn_Click(object? sender, RoutedEventArgs e)
    {
        NotesList.SelectedIndex = -1;
        _originalText = "";
        NoteText.Text = "";
        StatusLabel.Text = "";
        UpdateControls();
        NoteText.Focus();
    }

    private bool SaveNote()
    {
        if (!_loaded) return false;
        try
        {
            var index = NotesList.SelectedIndex;
            var snapshot = Selected is { } entry
                ? _store.Update(_snapshot, entry, NoteText.Text ?? "")
                : _store.Add(NoteText.Text ?? "");
            ShowSnapshot(snapshot, index >= 0 ? index : snapshot.Entries.Count - 1);
            StatusLabel.Text = "Note saved. TalkBuddy can read it with Agent Tools.";
            return true;
        }
        catch (Exception ex)
        {
            _conflict = ex is NotesStore.ChangedException;
            StatusLabel.Text = $"Couldn't save this note: {ex.Message}";
            UpdateControls();
            return false;
        }
    }

    private void SaveBtn_Click(object? sender, RoutedEventArgs e) => SaveNote();

    private void DeleteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry) return;
        try
        {
            var index = NotesList.SelectedIndex;
            var snapshot = _store.Delete(_snapshot, entry);
            ShowSnapshot(snapshot, Math.Min(index, snapshot.Entries.Count - 1));
            StatusLabel.Text = "Note deleted. Earlier chat messages are unchanged.";
        }
        catch (Exception ex)
        {
            _conflict = ex is NotesStore.ChangedException;
            StatusLabel.Text = $"Couldn't delete this note: {ex.Message}";
            UpdateControls();
        }
    }

    private void DiscardBtn_Click(object? sender, RoutedEventArgs e)
    {
        NoteText.Text = _originalText;
        UnsavedPanel.IsVisible = false;
        StatusLabel.Text = "Draft changes discarded.";
        UpdateControls();
    }

    private void ReloadBtn_Click(object? sender, RoutedEventArgs e) => ReloadNotes();
    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close();
    private void KeepEditingBtn_Click(object? sender, RoutedEventArgs e) => UnsavedPanel.IsVisible = false;
    private void DiscardCloseBtn_Click(object? sender, RoutedEventArgs e)
    {
        _discardOnClose = true;
        Close();
    }
    private void SaveCloseBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!IsDirty || SaveNote()) Close();
    }
}

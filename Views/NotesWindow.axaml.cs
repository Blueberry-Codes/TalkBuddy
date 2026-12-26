using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Data.Sqlite;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class NotesWindow : Window
{
    private readonly NotesStore _store;
    private readonly MemoryStore? _memory;
    private readonly string _soulName;
    private NotesStore.Snapshot _snapshot = new("", Array.Empty<NotesStore.Entry>());
    private string _originalText = "";
    private bool _ready;
    private bool _loading;
    private bool _loadingFacts;
    private bool _loadingProposals;
    private bool _loaded;
    private bool _conflict;
    private bool _discardOnClose;
    private bool _forgetAllArmed;
    private readonly List<int> _shownNotePositions = [];
    private const string EmptyNotesText = "Nothing saved yet. Add something you'd like TalkBuddy to remember, like how you like your answers.";
    private const string EmptyFactsText = "No facts yet. A fact is who, what kind, and the words themselves. A note stays a note.";
    private const string NothingMatchesText = "Nothing matches that search.";

    public NotesWindow() : this(new NotesStore()) { }

    public NotesWindow(NotesStore store, string? draft = null) : this(store, draft, null, null) { }

    public NotesWindow(NotesStore store, string? draft, MemoryStore? memory, string? soulName = null)
    {
        _store = store;
        _memory = memory;
        _soulName = MemoryStore.Clean(soulName ?? "");
        InitializeComponent();
        FactsBtn.IsVisible = memory is not null;
        if (_memory is not null)
        {
            _memory.ProposalsChanged += RefreshProposals;
            Closed += (_, _) => _memory.ProposalsChanged -= RefreshProposals;
        }
        if (_soulName.Length > 0)
        {
            SoulOnlyChk.IsVisible = true;
            SoulOnlyChk.Content = $"Only while {_soulName} is the soul";
        }
        _ready = true;
        ReloadNotes();
        ClearFactForm();
        ShowProposals(null);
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
        if (_memory is not null) _memory.TryReplaceNotes(_snapshot);
        BindNotes(selection);
        _originalText = Selected?.Text ?? "";
        NoteText.Text = _originalText;
        _loading = false;
        StorageLabel.Text = $"{snapshot.Entries.Count} saved note{(snapshot.Entries.Count == 1 ? "" : "s")} · " +
            $"{snapshot.Content.Length:N0} / {NotesStore.MaxNotesChars:N0} characters used";
        UnsavedPanel.IsVisible = false;
        UpdateControls();
    }

    private void BindNotes(int fullIndex)
    {
        var shown = FilteredNotes();
        NotesList.ItemsSource = shown;
        NotesList.SelectedIndex = _shownNotePositions.IndexOf(fullIndex);
        EmptyLabel.Text = _snapshot.Entries.Count == 0 ? EmptyNotesText
            : shown.Count == 0 ? NothingMatchesText
            : EmptyNotesText;
        EmptyLabel.IsVisible = shown.Count == 0;
    }

    private List<NotesStore.Entry> FilteredNotes()
    {
        var all = _snapshot.Entries;
        _shownNotePositions.Clear();
        var query = NoteSearch.Text;
        if (string.IsNullOrWhiteSpace(query) || all.Count == 0)
        {
            for (int i = 0; i < all.Count; i++) _shownNotePositions.Add(i);
            return all.ToList();
        }
        HashSet<int>? hits = null;
        if (_memory is not null)
        {
            try { hits = new HashSet<int>(_memory.SearchNotePositions(query)); }
            catch (SqliteException) { hits = null; }
        }
        var shown = new List<NotesStore.Entry>();
        for (int i = 0; i < all.Count; i++)
        {
            var matches = hits is not null
                ? hits.Contains(i)
                : MemoryStore.TextHasAllWords(all[i].Text, query);
            if (!matches) continue;
            shown.Add(all[i]);
            _shownNotePositions.Add(i);
        }
        return shown;
    }

    private int ShownFullIndex()
    {
        int at = NotesList.SelectedIndex;
        return at >= 0 && at < _shownNotePositions.Count ? _shownNotePositions[at] : -1;
    }

    private void NoteSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_ready || _loading || !_loaded) return;
        var index = ShownFullIndex();
        _loading = true;
        BindNotes(index);
        _originalText = Selected?.Text ?? "";
        NoteText.Text = _originalText;
        _loading = false;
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
        NoteSearch.IsEnabled = _loaded && !IsDirty;
        NewBtn.IsEnabled = _loaded && !IsDirty;
        ReloadBtn.IsEnabled = !IsDirty || _conflict || !_loaded;
        FactsBtn.IsEnabled = _memory is not null && !IsDirty;
        ProposalsBtn.IsEnabled = ProposalsBtn.IsVisible && _memory is not null && !IsDirty;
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
            var index = ShownFullIndex();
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
            var index = ShownFullIndex();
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

    private void FactsBtn_Click(object? sender, RoutedEventArgs e) => OpenFacts();

    private void ProposalsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!ProposalsBtn.IsVisible) return;
        OpenFacts();
    }

    private void OpenFacts()
    {
        if (_memory is null || IsDirty) return;
        _forgetAllArmed = false;
        NotesBody.IsVisible = false;
        FactsPanel.IsVisible = true;
        ShowFacts(null);
        ShowProposals(null);
    }

    private void BackToNotesBtn_Click(object? sender, RoutedEventArgs e)
    {
        _forgetAllArmed = false;
        FactsPanel.IsVisible = false;
        NotesBody.IsVisible = true;
        StatusLabel.Text = "";
    }

    private void ShowFacts(long? selectId)
    {
        if (_memory is null) return;
        _loadingFacts = true;
        var facts = _memory.ListFacts();
        IReadOnlyList<MemoryStore.Fact> shown = facts;
        var query = FactSearch.Text;
        if (!string.IsNullOrWhiteSpace(query))
        {
            try
            {
                var ids = new HashSet<long>(_memory.SearchFactIds(query));
                shown = facts.Where(fact => ids.Contains(fact.Id)).ToList();
            }
            catch (SqliteException)
            {
                shown = facts.Where(fact => MemoryStore.TextHasAllWords(
                    fact.Subject + " " + fact.Property + " " + fact.Value + " " + fact.Source, query)).ToList();
            }
        }
        FactList.ItemsSource = shown;
        FactsEmpty.Text = facts.Count == 0 ? EmptyFactsText : shown.Count == 0 ? NothingMatchesText : EmptyFactsText;
        FactsEmpty.IsVisible = shown.Count == 0;
        FactList.SelectedItem = selectId is long id ? shown.FirstOrDefault(fact => fact.Id == id) : null;
        _loadingFacts = false;
        if (FactList.SelectedItem is MemoryStore.Fact selected) FillFact(selected);
        else ClearFactForm();
        RefreshFactButtons();
    }

    private void ClearFactForm()
    {
        SubjectBox.Text = "you";
        PropertyBox.Text = "";
        ValueBox.Text = "";
        SourceBox.Text = "";
        PastChk.IsChecked = false;
        PinChk.IsChecked = false;
        SoulOnlyChk.IsChecked = false;
        FactHeading.Text = "New fact";
        RefreshFactButtons();
    }

    private void FillFact(MemoryStore.Fact fact)
    {
        SubjectBox.Text = fact.Subject;
        PropertyBox.Text = fact.Property;
        ValueBox.Text = fact.Value;
        SourceBox.Text = fact.Source;
        PastChk.IsChecked = !fact.IsCurrent;
        PinChk.IsChecked = fact.Pinned && fact.IsCurrent;
        SoulOnlyChk.IsChecked = fact.Soul.Length > 0;
        FactHeading.Text = fact.IsCurrent ? "Saved fact" : "Earlier value";
        RefreshFactButtons();
    }

    private void RefreshFactButtons() =>
        DeleteFactBtn.IsEnabled = FactList.SelectedItem is MemoryStore.Fact;

    private void FactSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_ready || _loadingFacts || _memory is null) return;
        var keep = (FactList.SelectedItem as MemoryStore.Fact)?.Id;
        ShowFacts(keep);
    }

    private void FactList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loadingFacts) return;
        _forgetAllArmed = false;
        if (FactList.SelectedItem is MemoryStore.Fact fact) FillFact(fact);
        else ClearFactForm();
    }

    private void NewFactBtn_Click(object? sender, RoutedEventArgs e)
    {
        _forgetAllArmed = false;
        _loadingFacts = true;
        FactList.SelectedIndex = -1;
        _loadingFacts = false;
        ClearFactForm();
        StatusLabel.Text = "";
        SubjectBox.Focus();
    }

    private void SaveFactBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_memory is null) return;
        _forgetAllArmed = false;
        try
        {
            var soul = SoulOnlyChk.IsChecked == true ? _soulName : "";
            var saved = _memory.Remember(
                SubjectBox.Text ?? "", PropertyBox.Text ?? "", ValueBox.Text ?? "",
                SourceBox.Text, soul, PastChk.IsChecked == true, PinChk.IsChecked == true);
            ShowFacts(saved.Fact.Id);
            StatusLabel.Text = saved.KeptPrevious
                ? "Fact saved. The earlier value is kept."
                : "Fact saved.";
        }
        catch (ArgumentException ex)
        {
            StatusLabel.Text = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            StatusLabel.Text = $"Couldn't save this fact: {ex.Message}";
        }
    }

    private void DeleteFactBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_memory is null || FactList.SelectedItem is not MemoryStore.Fact fact) return;
        _forgetAllArmed = false;
        try
        {
            _memory.Forget(fact.Id);
            ShowFacts(null);
            StatusLabel.Text = "Fact forgotten.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            StatusLabel.Text = $"Couldn't forget this fact: {ex.Message}";
        }
    }

    private void RefreshProposals()
    {
        if (!_ready) return;
        var keep = (ProposalList.SelectedItem as MemoryStore.Proposal)?.Id;
        ShowProposals(keep);
    }

    private void ShowProposals(long? selectId)
    {
        if (_memory is null)
        {
            ProposalsBtn.IsVisible = false;
            ProposalsCard.IsVisible = false;
            return;
        }
        var pending = _memory.ListPending();
        _loadingProposals = true;
        ProposalList.ItemsSource = pending;
        MemoryStore.Proposal? pick = selectId is long id ? pending.FirstOrDefault(row => row.Id == id) : null;
        ProposalList.SelectedItem = pick ?? (pending.Count > 0 ? pending[0] : null);
        _loadingProposals = false;
        var selected = ProposalList.SelectedItem as MemoryStore.Proposal;
        ProposalSource.Text = selected?.Source ?? "";
        AcceptProposalBtn.IsEnabled = selected is not null;
        SkipProposalBtn.IsEnabled = selected is not null;
        ProposalsCard.IsVisible = pending.Count > 0;
        ProposalsBtn.IsVisible = pending.Count > 0;
        UpdateControls();
    }

    private void ProposalList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loadingProposals) return;
        var selected = ProposalList.SelectedItem as MemoryStore.Proposal;
        ProposalSource.Text = selected?.Source ?? "";
        AcceptProposalBtn.IsEnabled = selected is not null;
        SkipProposalBtn.IsEnabled = selected is not null;
    }

    private void AcceptProposalBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_memory is null || ProposalList.SelectedItem is not MemoryStore.Proposal proposal) return;
        _forgetAllArmed = false;
        try
        {
            var saved = _memory.AcceptPending(proposal.Id);
            ShowFacts(saved.Fact.Id);
            StatusLabel.Text = saved.KeptPrevious
                ? "Fact saved. The earlier value is kept."
                : "Fact saved.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            StatusLabel.Text = ex.Message;
            ShowProposals(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            StatusLabel.Text = $"Couldn't save this fact: {ex.Message}";
        }
    }

    private void SkipProposalBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_memory is null || ProposalList.SelectedItem is not MemoryStore.Proposal proposal) return;
        _forgetAllArmed = false;
        try
        {
            _memory.DismissPending(proposal.Id);
            StatusLabel.Text = "Suggestion skipped. Nothing was saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            StatusLabel.Text = $"Couldn't skip this suggestion: {ex.Message}";
        }
    }

    private void ForgetAllFactsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_memory is null) return;
        if (!_forgetAllArmed)
        {
            _forgetAllArmed = true;
            StatusLabel.Text = "Press Forget all facts again to remove every fact. Notes stay.";
            return;
        }
        _forgetAllArmed = false;
        try
        {
            _memory.ForgetAllFacts();
            ShowFacts(null);
            StatusLabel.Text = "Facts forgotten. Notes stay.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            StatusLabel.Text = $"Couldn't forget the facts: {ex.Message}";
        }
    }
}

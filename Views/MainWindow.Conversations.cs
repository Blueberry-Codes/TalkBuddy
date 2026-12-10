using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TalkBuddy.Backends;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Views;

/// <summary>
/// The journal of saved conversations: listing, search, opening, auto-save, rename and delete.
/// <see cref="_allConvos"/> is the full list and <see cref="_filteredConvos"/> the searched view the
/// journal shows. Conversations are stored by <see cref="ConversationStore"/>, one file each.
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<ConversationItemVM> _allConvos = [];
    private readonly ObservableCollection<ConversationItemVM> _filteredConvos = [];
    private bool _suppressConvoChange = false;

    private void LoadConversationList()
    {
        _allConvos.Clear();
        foreach (var r in _store.LoadAll())
            _allConvos.Add(ToVM(r));
        FilterConversations(string.Empty);
    }

    private void AutoSaveConversation()
    {
        var messages = _chat.GetHistory()
            .Where(m => m.Role != MessageRole.System).ToList();
        if (messages.Count == 0 && Documents.Items.Count == 0)
        {
            // Nothing left worth keeping (e.g. the only document was removed from a brand-new
            // chat). Drop its record rather than leaving an empty entry in the sidebar forever.
            // Safety net: never delete a record whose saved copy still holds real messages.
            if (_currentConvo is not null && _currentConvo.Messages.All(m => m.Role == MessageRole.System))
            {
                var id = _currentConvo.Id;
                _currentConvo = null;
                _store.Delete(id);
                foreach (var vm in _allConvos.Where(v => v.Id == id).ToList()) _allConvos.Remove(vm);
                foreach (var vm in _filteredConvos.Where(v => v.Id == id).ToList()) _filteredConvos.Remove(vm);
            }
            return;
        }

        if (_currentConvo is null)
        {
            _currentConvo = new ConversationRecord
            {
                ModelName = _models.Active?.DisplayName ?? "",
                SoulName  = _souls.Active?.Name ?? ""
            };
            var first = messages.FirstOrDefault(m => m.Role == MessageRole.User);
            if (first is not null)
            {
                var raw = first.Content.Replace('\n', ' ').Trim();
                if (raw.Length == 0 && first.Pictures is { Count: > 0 } shown)
                    raw = shown.Count == 1 ? "A picture" : $"{shown.Count} pictures";
                _currentConvo.Title = raw.Length > 45 ? raw[..45].TrimEnd() + "…" : raw;
            }
            else if (Documents.Items.Count > 0)
                _currentConvo.Title = "Documents: " + Documents.Items[0].FileName;
        }

        _currentConvo.ModelName = _models.Active?.DisplayName ?? _currentConvo.ModelName;
        _currentConvo.SoulName  = _souls.Active?.Name ?? _currentConvo.SoulName;
        _currentConvo.Messages  = _chat.GetHistory().ToList();
        _currentConvo.Attachments = Documents.Items.ToList();
        _store.Save(_currentConvo);

        // Update existing VM in-place: same object is in both _allConvos and _filteredConvos,
        // so INPC propagates to the UI without any collection-change events that could
        // disturb ListBox selection state during a load.
        var existing = _allConvos.FirstOrDefault(v => v.Id == _currentConvo.Id);
        if (existing is not null)
        {
            existing.Title     = _currentConvo.Title;
            existing.DateLabel = FormatDate(_currentConvo.UpdatedAt);
        }
        else
        {
            // Brand-new conversation: insert at top of both lists
            var newVm = ToVM(_currentConvo);
            _allConvos.Insert(0, newVm);
            var term = ConvoSearch.Text ?? "";
            if (string.IsNullOrEmpty(term) || newVm.Title.Contains(term, StringComparison.OrdinalIgnoreCase))
                _filteredConvos.Insert(0, newVm);
        }
    }

    private void LoadConversation(ConversationItemVM vm)
    {
        StopSpeaking();
        _loadingConversation = true;
        try
        {
            SaveChatTurn();

            var record = _store.Load(vm.Id);
            if (record is null)
            {
                SetStatus("That conversation couldn't be opened.");
                Avalonia.Threading.Dispatcher.UIThread.Post(SelectCurrentInSidebar);
                return;
            }

            _currentConvo = record;
            _chat.LoadHistory(record.Messages);
            RestoreDocuments(record.Attachments);

            var soul = _souls.FindByName(record.SoulName);
            if (soul is not null)
            {
                _souls.SetActive(soul);
                _settings.LastSoulName = soul.Name;
                _saveSettings();
                UpdateCurrentSoulLabel(soul);
            }
            else if (!record.Messages.Any(m => m.Role == MessageRole.System) && _souls.Active is { } current)
            {
                // The saved chat has no persona of its own and its soul is gone: use the one the
                // header shows, instead of whatever the previous chat left behind.
                _chat.SetSystemPrompt(current.SystemPrompt);
            }

            _bobbles.Clear();
            foreach (var msg in record.Messages.Where(m => m.Role != MessageRole.System))
            {
                _bobbles.Add(new ChatBubbleVM { Role = msg.Role, Content = msg.Content, Timestamp = msg.Timestamp,
                    IsStopped = msg.IsStopped, FailureMessage = msg.Failure ?? "",
                    ImagePath = msg.ImagePath, Picture = LoadChatPicture(msg.ImagePath), UserPictures = msg.Pictures });
            }
            if (_chat.GetHistory().LastOrDefault()?.Role == MessageRole.User)
            {
                const string missing = "This question has no saved reply. Use \"try again\" below your message.";
                _chat.AddAssistantMessage("", failure: missing);
                _bobbles.Add(new ChatBubbleVM { Role = MessageRole.Assistant, FailureMessage = missing });
            }

            _userScrolled = false;
            ScrollToBottom();
            UpdateStatus();
            RefreshBubbleActions();
            SetChatContext(record.SoulName ?? "", record.ModelName ?? "", historical: true);

            _suppressConvoChange = true;
            ConvoList.SelectedItem = _filteredConvos.FirstOrDefault(v => v.Id == record.Id);
            _suppressConvoChange = false;
        }
        finally
        {
            _loadingConversation = false;
        }
    }

    private void SelectCurrentInSidebar()
    {
        if (_currentConvo is null) return;
        var vm = _filteredConvos.FirstOrDefault(v => v.Id == _currentConvo.Id);
        if (vm is null || ConvoList.SelectedItem == vm) return;
        _suppressConvoChange = true;
        ConvoList.SelectedItem = vm;
        _suppressConvoChange = false;
    }

    private void ConvoList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressConvoChange || _loadingConversation) return;
        if (!_isIdle)
        {
            // The chat shown can't change mid-reply: keep the highlight on it, so the journal and the chat agree
            SetStatus("Wait for the reply to finish, then open another conversation.");
            Avalonia.Threading.Dispatcher.UIThread.Post(SelectCurrentInSidebar);
            return;
        }
        if (ConvoList.SelectedItem is not ConversationItemVM vm) return;
        if (vm.Id == _currentConvo?.Id) return;
        LoadConversation(vm);
    }

    private void ConvoSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        SearchHint.IsVisible = string.IsNullOrEmpty(ConvoSearch.Text);
        FilterConversations(ConvoSearch.Text ?? string.Empty);
    }

    private void FilterConversations(string term)
    {
        _filteredConvos.Clear();
        var matches = string.IsNullOrEmpty(term)
            ? _allConvos
            : _allConvos.Where(v => v.Title.Contains(term, StringComparison.OrdinalIgnoreCase));
        foreach (var vm in matches) _filteredConvos.Add(vm);
    }

    private void ConvoList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(null).Properties.IsRightButtonPressed) return;
        // Avalonia right-click does not auto-select the ListBoxItem, so explicitly
        // select it so Rename/Delete target the right conversation.
        if (e.Source is not Visual src) return;
        var lbi = src.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (lbi?.DataContext is not ConversationItemVM vm) return;
        _suppressConvoChange = true;
        ConvoList.SelectedItem = vm;
        _suppressConvoChange = false;
    }

    private async void ConvoRename_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        if (ConvoList.SelectedItem is not ConversationItemVM vm) return;

        var dlg = new RenameDialog(vm.Title);
        var result = await dlg.ShowDialog<bool?>(this);
        if (result != true || string.IsNullOrWhiteSpace(dlg.NewTitle)) return;

        vm.Title = dlg.NewTitle.Trim();
        if (_currentConvo?.Id == vm.Id) _currentConvo.Title = vm.Title;

        var record = _store.Load(vm.Id);
        if (record is null) return;
        record.Title = vm.Title;
        try { _store.Save(record); }
        catch (Exception ex) { SetStatus($"Couldn't save the new name: {ex.Message}"); }

        _suppressConvoChange = true;
        FilterConversations(ConvoSearch.Text ?? string.Empty);
        ConvoList.SelectedItem = _filteredConvos.FirstOrDefault(v => v.Id == vm.Id);
        _suppressConvoChange = false;
    }

    /// <summary>Asks before a conversation goes to the Recycle Bin. Swapped out by the headless checks.</summary>
    internal Func<ConversationItemVM, Task<bool>>? ConfirmDeleteConversation { get; set; }

    private async void ConvoDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        // Right-clicking a ListBoxItem selects it first, so SelectedItem is the target.
        if (ConvoList.SelectedItem is not ConversationItemVM vm) return;

        var ask = ConfirmDeleteConversation
                  ?? (async item => await new DeleteConversationDialog(item.Title).ShowDialog<bool?>(this) == true);
        if (!await ask(vm) || !_isIdle) return;

        try { _store.MoveToRecycleBin(vm.Id); }
        catch (Exception ex) { SetStatus($"Couldn't delete it: {ex.Message}. Another program may be using the file; try again in a moment."); return; }
        _allConvos.Remove(vm);
        _filteredConvos.Remove(vm);
        ShowToast("Moved to the Recycle Bin. Restore it there to bring it back.", "IconTrash");

        if (_currentConvo?.Id == vm.Id)
        {
            _currentConvo = null;
            _chat.ClearHistory();
            _bobbles.Clear();
            RefreshBubbleActions();
            RestoreDocuments([]);
        }
    }

    private static ConversationItemVM ToVM(ConversationRecord r) => new()
    {
        Id        = r.Id,
        Title     = r.Title,
        DateLabel = FormatDate(r.UpdatedAt),
        ModelName = r.ModelName,
        SoulName  = r.SoulName
    };

    private static string FormatDate(DateTime utc)
    {
        var dt  = utc.ToLocalTime();
        var now = DateTime.Now;
        if (dt.Date == now.Date)             return dt.ToString("HH:mm");
        if (dt.Date == now.Date.AddDays(-1)) return "Yesterday";
        if (dt >= now.AddDays(-7))           return dt.ToString("ddd");
        return dt.ToString("MMM d");
    }
}

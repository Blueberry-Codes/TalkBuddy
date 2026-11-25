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

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ChatService _chat;
    private readonly SoulManager _souls;
    private readonly ModelManager _models;
    private readonly ConversationStore _store;
    private readonly NotesStore _notes;
    /// <summary>The saved-memory store this window uses (an isolated one in tests); shared with chat bubbles.</summary>
    internal NotesStore Notes => _notes;
    private readonly Action _saveSettings;
    private readonly bool _initializeNormally;
    private ILLMBackend _backend;
    private HowToWindow? _howToWin;
    private readonly ToolExecutor    _toolExecutor;
    private readonly AgentRunner     _agentRunner;
    private readonly GbnfAgentRunner _gbnfRunner;

    private readonly ObservableCollection<ChatBubbleVM> _bobbles = [];
    private readonly ObservableCollection<ConversationItemVM> _allConvos = [];
    private readonly ObservableCollection<ConversationItemVM> _filteredConvos = [];
    private ImageGenService? _imgGen;

    private ConversationRecord? _currentConvo;
    private CancellationTokenSource? _cts;
    private bool _isIdle = true;
    private bool _modelLoaded = false;
    private bool _suppressConvoChange = false;
    private bool _loadingConversation = false;
    private bool _userScrolled = false;
    private bool _wasStopped = false;
    private Action? _stopStreaming;
    private bool _openingModelPicker;

    public MainWindow() : this(AppSettings.Load()) { }

    public MainWindow(AppSettings settings, ILLMBackend? backend = null,
        ConversationStore? conversations = null, NotesStore? notes = null,
        Action? saveSettings = null, bool initialize = true)
    {
        InitializeComponent();

        _settings     = settings;
        _initializeNormally = initialize;
        _saveSettings = saveSettings ?? settings.Save;
        _store        = conversations ?? new ConversationStore();
        _notes        = notes ?? new NotesStore();
        _chat         = new ChatService();
        _souls        = new SoulManager();
        _backend      = backend ?? BackendFactory.Create(_settings);
        _toolExecutor = new ToolExecutor(_settings, _notes);
        _agentRunner  = new AgentRunner(_settings, _toolExecutor);
        _gbnfRunner   = new GbnfAgentRunner(_backend as LLamaSharpBackend, _toolExecutor, _settings);
        WireAgentRunner();
        WireGbnfRunner();

        if (_backend is ILocalModelBackend llm)
            llm.OnLoadStatus += s => Dispatcher.UIThread.Post(() => SetStatus(s));

        _models = new ModelManager(_backend);
        InitializeDocuments();

        BubbleList.ItemsSource = _bobbles;
        SendBtn.IsEnabled = false;
        ConvoList.ItemsSource = _filteredConvos;
        InitHearth();

        // Catch Enter in the TextBox before it inserts a newline
        InputBox.AddHandler(KeyDownEvent, InputBox_KeyDown, RoutingStrategies.Tunnel);

        // Global keyboard shortcuts
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);

        // Right-click on a ListBoxItem does NOT auto-select it in Avalonia, so
        // context menu Rename/Delete would target the wrong item. Capture it explicitly.
        ConvoList.AddHandler(PointerPressedEvent, ConvoList_PointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);

        // Restore window size/position from last session. WindowX >= 0 is the legacy
        // check for settings files written before HasWindowPosition existed.
        Width  = _settings.WindowWidth;
        Height = _settings.WindowHeight;
        if (_settings.HasWindowPosition || _settings.WindowX >= 0)
        {
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
            Position = new Avalonia.PixelPoint(_settings.WindowX, _settings.WindowY);
        }

        Closing += (_, _) =>
        {
            _cts?.Cancel();
            _stopStreaming?.Invoke();
            Documents.Cancel();
            SaveChatTurn();   // guarded: a failed save must not stop the window closing
            _settings.WindowWidth       = Width;
            _settings.WindowHeight      = Height;
            _settings.HasWindowPosition = true;
            _settings.WindowX           = Position.X;
            _settings.WindowY           = Position.Y;
            try { _saveSettings(); } catch { /* closing anyway; settings are best-effort here */ }
            DisposeImageStudioWhenIdle();
            // A deliberate quit may end a native image call midway; that is not a crash to report.
            ImageGenService.ClearCrashFlag();
            _howToWin?.Close();
        };

        LoadSouls();
        if (initialize) _ = InitAsync();
        else
        {
            _modelLoaded = _backend is not ILocalModelBackend;
            SetSendingState(false);
        }

        ApplySimplifiedMode(_settings.SimplifiedMode);
        OnlineFeaturesBtn.IsVisible = !_settings.OfflineMode;
        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        Opened -= OnWindowOpened;
        EnsureOnScreen();
        LoadConversationList();
        if (!_settings.ShowWelcomeOnLaunch) return;

        var dlg    = new WelcomeWindow();
        var action = await dlg.ShowDialog<WelcomeAction?>(this);

        _settings.ShowWelcomeOnLaunch = false;
        _saveSettings();

        if (action == WelcomeAction.CheckSetup)
        {
            var win = new SetupWindow(_settings);
            await win.ShowDialog<object?>(this);
        }
    }

    // ── Startup ──────────────────────────────────────────────────────────────

    private void EnsureOnScreen()
    {
        // A saved position can point at a monitor that's since been unplugged,
        // leaving the window stranded off-screen. Probe the title-bar area against
        // every current screen; if nothing overlaps, re-center on the primary.
        if (Screens.ScreenCount == 0) return;
        var probe = new PixelRect(Position.X, Position.Y, 120, 60);
        foreach (var screen in Screens.All)
            if (screen.WorkingArea.Intersects(probe)) return;

        var wa = (Screens.Primary ?? Screens.All[0]).WorkingArea;
        Position = new PixelPoint(
            wa.X + Math.Max(0, (wa.Width  - (int)Width)  / 2),
            wa.Y + Math.Max(0, (wa.Height - (int)Height) / 2));
    }

    private void LoadSouls()
    {
        var soulsDir = Path.Combine(AppContext.BaseDirectory, "Souls");
        _souls.LoadFromDirectory(soulsDir);
        SoulColors.UseSoulGlows(_souls.Souls);

        var last = _souls.FindByName(_settings.LastSoulName) ?? _souls.Souls.FirstOrDefault();
        if (last is not null)
        {
            _souls.SetActive(last);
            _chat.SetSystemPrompt(last.SystemPrompt);
            UpdateCurrentSoulLabel(last);
            UpdateBoundModelLabel(last);
        }
    }

    private void UpdateCurrentSoulLabel(SoulPreset soul)
    {
        ApplySoulLook(soul);
    }

    private async Task InitAsync()
    {
        SetStatus("Scanning models…");
        if (string.Equals(_settings.ModelsFolder, AppSettings.DefaultModelsFolder, StringComparison.OrdinalIgnoreCase))
            ModelFolders.EnsureMainFolder(_settings);
        await RefreshModelsAsync();
        WatchModelFolders();

        // If the previous session hard-crashed during native model loading the flag file
        // still exists — skip auto-load to avoid crashing again immediately.
        if (File.Exists(AppSettings.LoadFlagPath))
        {
            string failedName = "";
            try { failedName = Path.GetFileNameWithoutExtension(
                      File.ReadAllText(AppSettings.LoadFlagPath).Trim()); }
            catch { }
            try { File.Delete(AppSettings.LoadFlagPath); } catch { }
            SetStatus($"⚠ Previous session may have crashed loading '{failedName}' — select a model to continue");
        }
        else if (_backend is ILocalModelBackend && !string.IsNullOrEmpty(_settings.LastModelPath))
        {
            var last = _models.Models.FirstOrDefault(m => m.Id == _settings.LastModelPath);
            if (last is not null)
            {
                _models.SetActive(last);
                SetModelDisplay(last);
                UpdateStatus();   // header reflects model immediately, before the heavy load
                SetStatus($"Auto-loading last model: {last.DisplayName}…");
                await LoadModelAsync(last);
                return;
            }
        }

        if (_backend is not ILocalModelBackend)
        {
            _modelLoaded = true;
            UpdateChatAvailability();
        }

        UpdateStatus();
    }

    // ── Soul ────────────────────────────────────────────────────────────────

    private void ApplySoul(SoulPreset soul)
    {
        _souls.SetActive(soul);
        _settings.LastSoulName = soul.Name;
        _saveSettings();
        _chat.SetSystemPrompt(soul.SystemPrompt);
        UpdateCurrentSoulLabel(soul);
        UpdateStatus();
        UpdateBoundModelLabel(soul);

        if (_settings.SoulModelBindings.TryGetValue(soul.Name, out var boundId))
        {
            var model = _models.Models.FirstOrDefault(m => m.Id == boundId);
            if (model is not null && model.Id != _models.Active?.Id && !ModelIsFree)
            {
                // Don't swap the displayed/active model while the old one is still busy: the load
                // would be refused and the header would describe a model that isn't loaded.
                SetStatus($"Soul set. Its pinned model, {model.DisplayName}, will need picking again once the current reply or image finishes.");
            }
            else if (model is not null && model.Id != _models.Active?.Id)
            {
                _models.SetActive(model);
                SetModelDisplay(model);

                if (_backend is ILocalModelBackend)
                    _ = LoadModelAsync(model, preserveConversation: true);
                else
                {
                    _settings.OllamaModel = model.Id;
                    _saveSettings();
                    UpdateStatus();
                }
            }
        }
    }

    private void UpdateBoundModelLabel(SoulPreset soul)
    {
        if (_settings.SoulModelBindings.TryGetValue(soul.Name, out var modelId))
        {
            var model = _models.Models.FirstOrDefault(m => m.Id == modelId);
            BoundModelLabel.Text = model is not null
                ? $"📌 {model.DisplayName}"
                : "📌 (bound model not loaded)";
        }
        else
        {
            BoundModelLabel.Text = "";
        }
    }

    private void PinModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        var soul = _souls.Active;
        if (soul is null) { SetStatus("No soul selected to bind"); return; }
        if (_models.Active is null) { SetStatus("No model loaded to bind"); return; }

        _settings.SoulModelBindings[soul.Name] = _models.Active.Id;
        _saveSettings();
        UpdateBoundModelLabel(soul);
        SetStatus($"📌 Bound {_models.Active.DisplayName} → {soul.Name}");
    }

    // Keeps name-keyed settings in step when Soul Manager renames (newName set) or deletes (null) a soul.
    private void OnSoulRenamed(string oldName, string? newName)
    {
        var key = _settings.SoulModelBindings.Keys
            .FirstOrDefault(k => k.Equals(oldName, StringComparison.OrdinalIgnoreCase));
        if (key is not null)
        {
            var model = _settings.SoulModelBindings[key];
            _settings.SoulModelBindings.Remove(key);
            if (newName is not null) _settings.SoulModelBindings[newName] = model;
        }

        var activeWasOld = _souls.Active?.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase) == true;
        if (_settings.LastSoulName.Equals(oldName, StringComparison.OrdinalIgnoreCase) || activeWasOld)
            _settings.LastSoulName = newName ?? "";

        _saveSettings();
    }

    // ── Model ───────────────────────────────────────────────────────────────

    private async Task RefreshModelsAsync()
    {
        RefreshModelsBtn.IsEnabled = false;
        await _models.RefreshAsync();
        SetModelDisplay(_models.Active);
        UpdateChatAvailability();
        UpdateNoModelCard();

        if (_backend is not ILocalModelBackend)
        {
            _modelLoaded = true;
            UpdateChatAvailability();
        }

        UpdateStatus();
    }

    private async void RefreshModelsBtn_Click(object? sender, RoutedEventArgs e)
        => await RefreshModelsAsync();

    private async void ModelPickerBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!ModelIsFree || _openingModelPicker) return;
        if (!_models.SupportsListing && _models.Models.Count == 0) { SetStatus("No models found — check your Models Folder in Settings"); return; }

        HardwareProfile? hardware;
        _openingModelPicker = true;
        ModelPickerBtn.IsEnabled = false;
        try
        {
            hardware = _settings.BackendType is BackendType.LLamaSharp or BackendType.BuiltIn
                ? await Task.Run(HardwareProfile.Detect) : new HardwareProfile([], 0);
        }
        catch { hardware = null; }
        finally { _openingModelPicker = false; UpdateChatAvailability(); }
        if (!ModelIsFree) { SetStatus("Wait for the current model operation to finish before choosing another model."); return; }
        var win = new ModelPickerWindow(
            _models.Models,
            _settings.FavoriteChatModels,
            _models.Active?.Id,
            _saveSettings,
            "Choose a model",
            toolsActive: _settings.ToolsEnabled && !string.IsNullOrWhiteSpace(_settings.WorkspaceFolder),
            hardware: hardware, cpuOnly: !_settings.GpuModeAuto && _settings.GpuMode == "CPU");

        var result = await win.ShowDialog<ModelInfo?>(this);
        if (result == null) return;
        if (!ModelIsFree) { SetStatus("The model is busy right now. Pick the model again once the current reply or image finishes."); return; }

        _models.SetActive(result);
        SetModelDisplay(result);

        if (_backend is ILocalModelBackend)
            _ = LoadModelAsync(result, preserveConversation: true);
        else
        {
            _settings.OllamaModel = result.Id;
            _saveSettings();
            UpdateStatus();
        }
    }

    private void SetModelDisplay(ModelInfo? model)
    {
        ModelChipText.Text = model is not null ? AppHelpers.TruncateName(model.DisplayName, 34) : "Choose a model";
    }

    private async Task LoadModelCoreAsync(ModelInfo model, bool preserveConversation = false)
    {
        if (_backend is not ILocalModelBackend llm) return;

        SaveChatTurn();
        if (!preserveConversation)
        {
            bool keepUnsentDocuments = (Documents.Items.Count > 0 || Documents.IsBusy)
                && !_chat.GetHistory().Any(message => message.Role != MessageRole.System);
            if (!keepUnsentDocuments) _currentConvo = null;
            _chat.ClearHistory();
            _bobbles.Clear();
            if (!keepUnsentDocuments) RestoreDocuments([]);
        }
        _modelLoaded = false;
        SendBtn.IsEnabled = false;

        // Crash-flag write/delete happens inside LoadModelAsync — covers every load path.
        using var cts = new CancellationTokenSource();
        await llm.LoadModelAsync(model.Id, cts.Token);

        if (llm.IsModelLoaded)
        {
            _settings.LastModelPath = model.Id;
            _saveSettings();
            _modelLoaded = true;
            UpdateChatAvailability();
            if (llm is EngineBackend && IsBiggerThanGraphicsMemory(model.Id))
                ShowToast(GgufReader.Read(model.Id) is { IsMixtureOfExperts: true }
                    ? "Part of this model runs on the processor because it's bigger than your graphics card's memory. As a mixture-of-experts model it should still be quick."
                    : "Part of this model runs on the processor because it's bigger than your graphics card's memory, so replies are slower.", "IconInfo");
            if (llm.CpuFallbackActive)
                SetStatus("⚠ GPU unavailable — model loaded on CPU (slower, but working)");
        }
        else if (llm is EngineBackend && llm.LastLoadException is { } engineEx)
        {
            // The engine explains its own failures in plain words; there is no CPU switch to offer.
            SetStatus(engineEx.Message);
            ShowToast(engineEx.Message, "IconInfo");
        }
        else if (llm.LastLoadException is { } loadEx)
        {
            var arch = Services.GgufReader.Read(model.Id)?.Architecture;
            var dlg = new ModelLoadErrorDialog(loadEx, Path.GetFileName(model.Id),
                _settings.GpuModeAuto ? "Auto" : _settings.GpuMode,
                classicEngine: llm is LLamaSharpBackend, architecture: arch,
                engineAvailable: Services.EngineHost.FindServer() is not null);
            var choice = await dlg.ShowDialog<ModelLoadChoice?>(this);
            if (choice == ModelLoadChoice.UseEngine)
            {
                // The model is fine; the classic engine is just too old for it. Switch and load it there.
                _settings.BackendType = BackendType.BuiltIn;
                _settings.EngineChoiceMade = true;
                _saveSettings();
                ReplaceBackend();
                await RefreshModelsAsync();
                var again = _models.Models.FirstOrDefault(m => string.Equals(m.Id, model.Id, StringComparison.OrdinalIgnoreCase));
                if (again is not null)
                {
                    _models.SetActive(again);
                    SetModelDisplay(again);
                    _loadingChatModel = false;
                    await LoadModelAsync(again, preserveConversation: true);
                }
                ShowToast("Now using the built-in engine. You can switch back in Settings, under Chat.", "IconEngine");
                return;
            }
            if (choice == ModelLoadChoice.SwitchToCpu)
            {
                // Auto mode ignores GpuMode entirely — it must be turned off too,
                // or the retry repeats the exact same strategy that just failed.
                _settings.GpuModeAuto = false;
                _settings.GpuMode = "CPU";
                _saveSettings();
                SetStatus("Switching to CPU mode, retrying…");
                await llm.LoadModelAsync(model.Id);
                if (llm.IsModelLoaded)
                {
                    _settings.LastModelPath = model.Id;
                    _saveSettings();
                    _modelLoaded = true;
                    UpdateChatAvailability();
                }
            }
        }

        UpdateStatus();
    }

    // ── Chat ────────────────────────────────────────────────────────────────

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.N:
                    e.Handled = true;
                    if (_isIdle) NewChatBtn_Click(null, new RoutedEventArgs());
                    break;
                case Key.K:
                    // Ctrl+K: the command palette, from anywhere in the window.
                    e.Handled = true;
                    InputBox.Focus();
                    CommandPopup.IsOpen = true;
                    break;
                case Key.OemComma:
                    e.Handled = true;
                    SettingsBtn_Click(null, new RoutedEventArgs());
                    break;
                case Key.E:
                    e.Handled = true;
                    ExportBtn_Click(null, new RoutedEventArgs());
                    break;
                case Key.I:
                    e.Handled = true;
                    ImageGenBtn_Click(null, new RoutedEventArgs());
                    break;
            }
        }
        else if (e.Key == Key.Escape && !_isIdle)
        {
            e.Handled = true;
            StopBtn_Click(null, new RoutedEventArgs());
        }
    }

    private void InputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (_isIdle && _modelLoaded) SendMessage();
        }
    }

    private void SendBtn_Click(object? sender, RoutedEventArgs e) => SendMessage();

    // ── Inline bubble actions (Copy / Regenerate) ───────────────────────────

    // The one bubble currently wired for Regenerate — always the most recent finished
    // assistant reply. Tracked so its event subscription can be cleanly torn down before
    // the next bubble takes over (or when nothing should be regenerable anymore).
    private ChatBubbleVM? _regenerableBubble;
    private ChatBubbleVM? _retryableUser;

    private void RefreshBubbleActions()
    {
        if (_retryableUser is not null)
        {
            _retryableUser.CanRetry = false;
            _retryableUser.IsLatestUser = false;
            _retryableUser.RetryRequested -= RegenerateResponse;
            _retryableUser.EditRequested -= ResendEditedPrompt;
            _retryableUser = null;
        }
        var latestUser = _bobbles.LastOrDefault(bubble => bubble.IsUser);
        if (latestUser is not null)
        {
            latestUser.IsLatestUser = true;
            latestUser.CanRetry = CanStartTurn;
            latestUser.RetryRequested += RegenerateResponse;
            latestUser.EditRequested += ResendEditedPrompt;
            _retryableUser = latestUser;
        }
        if (_regenerableBubble is not null)
        {
            _regenerableBubble.CanRegenerate = false;
            _regenerableBubble.RegenerateRequested -= RegenerateResponse;
            _regenerableBubble = null;
        }

        if (!CanStartTurn || _bobbles.Count == 0) return;

        // Tool activity pills can end up after the reply bubble in the list — AgentRunner
        // adds the reply bubble upfront (so the "thinking" cursor shows immediately) and
        // then appends a pill per tool call during that same turn, so _bobbles[^1] is often
        // a pill, not the actual reply. Walk back past any trailing pills to find it.
        ChatBubbleVM? last = null;
        for (int i = _bobbles.Count - 1; i >= 0; i--)
        {
            if (_bobbles[i].IsToolActivity) continue;
            last = _bobbles[i];
            break;
        }
        if (last is null || !last.IsAssistant || last.IsStreaming) return;

        last.CanRegenerate = true;
        last.RegenerateRequested += RegenerateResponse;
        _regenerableBubble = last;
    }

    private void NewChatBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        SaveChatTurn();
        _currentConvo = null;
        _chat.ClearHistory();
        // A loaded chat may have left an older persona (deleted/renamed soul) as the system prompt.
        if (_souls.Active is { } activeSoul) _chat.SetSystemPrompt(activeSoul.SystemPrompt);
        _bobbles.Clear();
        RestoreDocuments([]);
        RefreshBubbleActions();
        _suppressConvoChange = true;
        ConvoList.SelectedItem = null;
        _suppressConvoChange = false;
        SearchHint.IsVisible = string.IsNullOrEmpty(ConvoSearch.Text);
        SetStatus("New conversation");
        SetChatContext(_souls.Active?.Name ?? "", _models.Active?.DisplayName ?? "");
    }

    // ── Conversation history ────────────────────────────────────────────────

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

        // Update existing VM in-place — same object is in both _allConvos and _filteredConvos,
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
            // Brand-new conversation — insert at top of both lists
            var newVm = ToVM(_currentConvo);
            _allConvos.Insert(0, newVm);
            var term = ConvoSearch.Text ?? "";
            if (string.IsNullOrEmpty(term) || newVm.Title.Contains(term, StringComparison.OrdinalIgnoreCase))
                _filteredConvos.Insert(0, newVm);
        }
    }

    private void LoadConversation(ConversationItemVM vm)
    {
        _loadingConversation = true;
        try
        {
            SaveChatTurn();

            var records = _store.LoadAll();
            var record = records.FirstOrDefault(r => r.Id == vm.Id);
            if (record is null) return;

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
                    ImagePath = msg.ImagePath, Picture = LoadChatPicture(msg.ImagePath) });
            }
            if (_chat.GetHistory().LastOrDefault()?.Role == MessageRole.User)
            {
                const string missing = "This question has no saved reply. Use Retry below your message to try again.";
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
        if (_suppressConvoChange || _loadingConversation || !_isIdle) return;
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

        var records = _store.LoadAll();
        var record = records.FirstOrDefault(r => r.Id == vm.Id);
        if (record is null) return;
        record.Title = vm.Title;
        _store.Save(record);

        _suppressConvoChange = true;
        FilterConversations(ConvoSearch.Text ?? string.Empty);
        ConvoList.SelectedItem = _filteredConvos.FirstOrDefault(v => v.Id == vm.Id);
        _suppressConvoChange = false;
    }

    private void ConvoDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        // Right-clicking a ListBoxItem selects it first, so SelectedItem is the target.
        if (ConvoList.SelectedItem is not ConversationItemVM vm) return;

        _store.Delete(vm.Id);
        _allConvos.Remove(vm);
        _filteredConvos.Remove(vm);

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

    // ── Export / Copy ───────────────────────────────────────────────────────

    private async void ExportBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_bobbles.Count == 0) { SetStatus("Nothing to export"); return; }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Conversation",
            SuggestedFileName = $"TalkBuddy_{DateTime.Now:yyyy-MM-dd_HH-mm}",
            FileTypeChoices =
            [
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
                new FilePickerFileType("Text")     { Patterns = ["*.txt"] }
            ]
        });

        if (file is null) return;

        var isMarkdown = file.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        var text = BuildConversationText(isMarkdown);
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream, Encoding.UTF8);
        await writer.WriteAsync(text);
        SetStatus($"Saved → {file.Name}");
    }

    private async void CopyAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_bobbles.Count == 0) return;
        var text = BuildConversationText(markdown: false);
        await Clipboard!.SetTextAsync(text);
        ShowToast("Copied the whole conversation", "IconCopy");
    }

    private string BuildConversationText(bool markdown)
    {
        var sb    = new StringBuilder();
        var model = _models.Active?.DisplayName ?? "Unknown";
        var soul  = _souls.Active?.Name ?? "Unknown";

        if (markdown)
        {
            sb.AppendLine("# TalkBuddy Conversation");
            sb.AppendLine($"**Soul:** {soul}  |  **Model:** {model}");
            sb.AppendLine($"**Date:** {DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine($"TalkBuddy Conversation — {DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine($"Soul: {soul} | Model: {model}");
            sb.AppendLine(new string('-', 50));
            sb.AppendLine();
        }

        if (Documents.Items.Count > 0)
        {
            sb.AppendLine(markdown ? "## Attached documents" : "Attached documents:");
            foreach (var document in Documents.Items)
                sb.AppendLine($"- {document.FileName} ({document.Description})");
            sb.AppendLine();
        }

        foreach (var bubble in _bobbles)
        {
            if (bubble.IsToolActivity)
            {
                if (!string.IsNullOrWhiteSpace(bubble.ToolSummary))
                {
                    sb.AppendLine(markdown ? $"*{bubble.ToolSummary}*" : $"[{bubble.ToolSummary}]");
                    sb.AppendLine();
                }
                continue;
            }

            var speaker = bubble.IsUser ? "You" : soul;
            if (markdown)
            {
                sb.AppendLine($"**{speaker}:**");
                sb.AppendLine(bubble.Content.Trim());
            }
            else
            {
                sb.AppendLine($"{speaker}:");
                sb.AppendLine(bubble.Content.Trim());
            }
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(bubble.FailureMessage))
            {
                sb.AppendLine($"[Reply status: {bubble.FailureMessage}]");
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    // ── Tools toggle ────────────────────────────────────────────────────────

    private void ToolsToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ToolsEnabled = !_settings.ToolsEnabled;
        _saveSettings();
        UpdateToolsBtn();
    }

    private void UpdateToolsBtn()
    {
        var on = _settings.ToolsEnabled;
        ToolsLabel.Text = on ? "Tools on" : "Tools";
        ToolsToggleBtn.Classes.Set("on", on);   // HearthPill glows amber when on
    }

    // ── Simplified mode ─────────────────────────────────────────────────────

    private void SimplifiedToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.SimplifiedMode = !_settings.SimplifiedMode;
        _saveSettings();
        ApplySimplifiedMode(_settings.SimplifiedMode);
    }

    private void ApplySimplifiedMode(bool simplified)
    {
        // Simple view hides the journal/rail and the model choice; the presence stays.
        ModelPickerPanel.IsVisible = !simplified;
        ApplyJournalMode();
        SimplifiedText.Text = simplified ? "Full view" : "Simple view";
    }

    // ── Image Gen ───────────────────────────────────────────────────────────

    private void ImageGenBtn_Click(object? sender, RoutedEventArgs e)
    {
        OpenImageStudio();
    }

    // ── Settings ────────────────────────────────────────────────────────────

    private void SetupBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new SetupWindow(_settings);
        win.Show(this);
    }

    private async void MemoryBtn_Click(object? sender, RoutedEventArgs e)
        => await new NotesWindow(_notes).ShowDialog(this);

    private void HowToBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_howToWin is not null) { _howToWin.Activate(); return; }
        _howToWin = new HowToWindow(TryUseStarterPrompt);
        _howToWin.Closed += (_, _) => _howToWin = null;
        _howToWin.Show();
    }

    private async void AboutBtn_Click(object? sender, RoutedEventArgs e)
    {
        await new AboutWindow().ShowDialog(this);
    }

    private async void SettingsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!ModelIsFree) return;
        var oldBackendType = _settings.BackendType;
        var win = new SettingsWindow(_settings);
        if (await win.ShowDialog<bool?>(this) == true)
        {
            OnlineFeaturesBtn.IsVisible = !_settings.OfflineMode;
            ApplyAnimationSetting();

            // Only tear down and rebuild the backend when its architecture actually changed
            // (LLamaSharp/Ollama/llama.cpp). Everything else — GPU mode, context size, theme,
            // tool settings — used to unconditionally dispose the loaded model here, silently
            // breaking an in-progress conversation over a completely unrelated setting change.
            // Re-selecting the same model in the picker already forces a fresh load if someone
            // wants a load-time setting (GPU mode, context size) applied immediately.
            if (_settings.BackendType != oldBackendType) ReplaceBackend();

            _ = RefreshModelsAsync();
        }
    }

    /// <summary>Builds the backend for the current BackendType (after Settings, or the newcomer switch).</summary>
    private void ReplaceBackend()
    {
        if (_backend is ILocalModelBackend old) old.Dispose();
        _backend = BackendFactory.Create(_settings);
        _imageStudio?.SetChatBackend(_backend as ILocalModelBackend);
        if (_backend is ILocalModelBackend llm)
            llm.OnLoadStatus += s => Dispatcher.UIThread.Post(() => SetStatus(s));

        _gbnfRunner.SetBackend(_backend as LLamaSharpBackend);
        _models.SetBackend(_backend);
        _modelLoaded = false;
        SendBtn.IsEnabled = false;
    }

    // ── Agent runner wiring ────────────────────────────────────────────────

    /// <summary>The tool confirmation on screen, if any, so Stop can answer it ("Don't allow").</summary>
    private ToolConfirmDialog? _openToolConfirm;

    private void WireAgentRunner()
    {
        _agentRunner.ConfirmWrite = (toolName, path, contentPreview) =>
        {
            var tcs = new TaskCompletionSource<bool>();
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var dlg    = new ToolConfirmDialog(toolName, path, contentPreview);
                    _openToolConfirm = dlg;
                    var result = await dlg.ShowDialog<bool?>(this) == true;
                    if (ReferenceEquals(_openToolConfirm, dlg)) _openToolConfirm = null;
                    tcs.SetResult(result);
                }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        };
    }

    private void WireGbnfRunner()
    {
        _gbnfRunner.ConfirmWrite = (toolName, path, contentPreview) =>
        {
            var tcs = new TaskCompletionSource<bool>();
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var dlg    = new ToolConfirmDialog(toolName, path, contentPreview);
                    _openToolConfirm = dlg;
                    var result = await dlg.ShowDialog<bool?>(this) == true;
                    if (ReferenceEquals(_openToolConfirm, dlg)) _openToolConfirm = null;
                    tcs.SetResult(result);
                }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        };
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private void SetSendingState(bool sending)
    {
        UpdateChatAvailability();
        StopBtn.IsVisible     = sending;
        StopBtn.IsEnabled = sending;
        SetPresenceMood(sending ? Controls.OrbMood.Thinking : Controls.OrbMood.Idle);
        if (!sending) UpdateStatus();
        else SetStatus("Thinking…");
    }

    private void SetStatus(string text) => StatusText.Text = text;

    /// <summary>The quiet status line under the soul's name in the header.</summary>
    private void SetChatContext(string soul, string model, bool historical = false)
    {
        _contextText = string.IsNullOrEmpty(model)
            ? "Choose a model to start talking"
            : historical
                ? $"from an earlier chat  ·  {model}"
                : model;
        if (HeaderOrb.Mood == Controls.OrbMood.Idle) ChatContextLabel.Text = _contextText;
    }

    private void UpdateStatus()
    {
        UpdateToolsBtn();
        SetChatContext(_souls.Active?.Name ?? "", _models.Active?.DisplayName ?? "");
        // _modelLoaded can flip outside the send/receive cycle (Settings save, model switch,
        // InitAsync) — UpdateStatus already runs at every one of those points, so re-check
        // here too or the ↺ icon can sit visible on a bubble after the model's gone.
        RefreshBubbleActions();

        // LLM was unloaded by Image Studio (Low VRAM swap) — show paused state
        if (_modelLoaded && _backend is ILocalModelBackend { IsModelLoaded: false })
        {
            SetStatus("💤 Chat paused to make room for images. Send a message to reload; the first reply may take longer");
            return;
        }

        var modelName    = _models.Active?.DisplayName ?? "no model";
        var soulName     = _souls.Active?.Name ?? "no soul";
        var backendLabel = _settings.BackendType switch
        {
            BackendType.LLamaSharp => _settings.GpuModeAuto
                                    ? "GGUF · Auto"
                                    : $"GGUF · {_settings.GpuMode}",
            BackendType.Ollama     => "Ollama",
            BackendType.LlamaCpp   => "llama.cpp",
            BackendType.BuiltIn    => "Engine",
            _                      => "?"
        };
        SetStatus($"{backendLabel} · {modelName} · {soulName}");
    }

    // ── Online Features ────────────────────────────────────────────────────

    private void OnlineFeaturesBtn_Click(object? sender, RoutedEventArgs e)
    {
        LaunchCompanion();
    }

    private void ChatScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // Ignore events caused by content growing (new tokens) — only track user-initiated scrolls
        if (e.ExtentDelta.Y != 0) return;
        var scrollableHeight = ChatScroll.Extent.Height - ChatScroll.Viewport.Height;
        var atBottom = ChatScroll.Offset.Y >= scrollableHeight - 30;
        _userScrolled = !atBottom;
    }

    private void ScrollToBottom()
    {
        if (!_userScrolled)
            Dispatcher.UIThread.Post(
                () => ChatScroll.Offset = new Vector(ChatScroll.Offset.X, double.MaxValue),
                DispatcherPriority.Render);
    }
}

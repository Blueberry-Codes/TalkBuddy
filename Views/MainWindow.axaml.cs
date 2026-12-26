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
    private readonly MemoryStore? _memory;
    /// <summary>The saved-memory store this window uses (an isolated one in tests); shared with chat bubbles.</summary>
    internal NotesStore Notes => _notes;
    private readonly Action _saveSettings;
    private readonly bool _initializeNormally;
    private ILLMBackend _backend;
    private HowToWindow? _howToWin;
    private bool _quitPending;   // closing: waiting for the tool windows to finish closing first
    private readonly ToolExecutor    _toolExecutor;
    private readonly AgentRunner     _agentRunner;
    private readonly GbnfAgentRunner _gbnfRunner;

    private readonly ObservableCollection<ChatBubbleVM> _bobbles = [];
    private ImageGenService? _imgGen;

    private ConversationRecord? _currentConvo;
    private CancellationTokenSource? _cts;
    private bool _isIdle = true;
    private bool _modelLoaded = false;
    private bool _loadingConversation = false;
    private bool _userScrolled = false;
    private bool _wasStopped = false;
    private Action? _stopStreaming;
    private bool _openingModelPicker;

    public MainWindow() : this(AppSettings.Load()) { }

    public MainWindow(AppSettings settings, ILLMBackend? backend = null,
        ConversationStore? conversations = null, NotesStore? notes = null,
        Action? saveSettings = null, bool initialize = true, MemoryStore? memory = null)
    {
        InitializeComponent();

        _settings     = settings;
        _initializeNormally = initialize;
        _saveSettings = saveSettings ?? settings.Save;
        _store        = conversations ?? new ConversationStore();
        _notes        = notes ?? new NotesStore();
        // Isolated checks pass initialize: false and no store, so they never open the real memory.db.
        _memory       = memory ?? (initialize ? new MemoryStore() : null);
        if (_memory is not null)
        {
            _notes.Changed += SyncMemoryFromNotes;
            SyncMemoryFromNotes();
        }
        _chat         = new ChatService();
        _souls        = new SoulManager();
        _backend      = backend ?? BackendFactory.Create(_settings);
        _toolExecutor = new ToolExecutor(_settings, _notes);
        _agentRunner  = new AgentRunner(_settings, _toolExecutor);
        _gbnfRunner   = new GbnfAgentRunner(_backend as LLamaSharpBackend, _toolExecutor, _settings);
        WireToolConfirmations();

        if (_backend is ILocalModelBackend llm)
            llm.OnLoadStatus += s => Dispatcher.UIThread.Post(() => SetStatus(s));

        _models = new ModelManager(_backend);
        InitializeDocuments();
        InitializePictures();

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

        Closing += (_, e) =>
        {
            // Tool windows close first. Windows finishes closing a window a moment after it's asked,
            // so this close waits and then happens by itself once they're gone. If one is still open
            // after a moment, it's asking about unsaved changes: give up the quit and say so.
            if (Helpers.ToolWindows.HasOpenFrom(this))
            {
                e.Cancel = true;
                if (_quitPending) return;
                _quitPending = true;
                Helpers.ToolWindows.CloseAllFrom(this, () => { if (_quitPending) Close(); });
                DispatcherTimer.RunOnce(() =>
                {
                    if (!_quitPending || !Helpers.ToolWindows.HasOpenFrom(this)) return;
                    _quitPending = false;
                    Helpers.ToolWindows.ForgetQuit(this);
                    SetStatus("A window is asking about unsaved changes. Answer it, then close TalkBuddy again.");
                }, TimeSpan.FromSeconds(1.5));
                return;
            }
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
        };
        Closed += (_, _) =>
        {
            DisposeVoice();   // NAudio plays and records on threads of its own; don't leave them running
            ChatPictures.Delete(_pendingPictures);   // copies of pictures that never went with a message
            // Let go of the chat model, the engine and chat's picture helper. Only when nothing is
            // mid-reply or mid-picture: a native call cut off halfway can crash on the way out, and
            // the process ending cleans that case up anyway.
            if (!ModelIsFree || _chatPainting) return;
            try { (_backend as IDisposable)?.Dispose(); } catch { }
            try { _chatPictures?.Dispose(); } catch { }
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

        if (action == WelcomeAction.CheckSetup) OpenSetup();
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
        // still exists: skip auto-load to avoid crashing again immediately.
        if (File.Exists(AppSettings.LoadFlagPath))
        {
            string failedName = "";
            try { failedName = Path.GetFileNameWithoutExtension(
                      File.ReadAllText(AppSettings.LoadFlagPath).Trim()); }
            catch { }
            try { File.Delete(AppSettings.LoadFlagPath); } catch { }
            SetStatus($"TalkBuddy may have closed while loading '{failedName}' last time. Choose a model to continue.");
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
                ? $"Pinned to {model.DisplayName}"
                : "Pinned to a model that isn't here any more";
        }
        else
        {
            BoundModelLabel.Text = "";
        }
        RefreshPinText();
    }

    /// <summary>The pin row says what clicking it will do: pin this model to the soul, or undo that pin.</summary>
    private void RefreshPinText()
    {
        if (_souls.Active is not { } soul) return;
        var name = DisplaySoulName(soul.Name);
        PinText.Text = IsPinnedHere(soul)
            ? $"Stop always using this model with {name}"
            : $"Always use this model with {name}";
    }

    private bool IsPinnedHere(SoulPreset soul) =>
        _models.Active is { } model && _settings.SoulModelBindings.TryGetValue(soul.Name, out var id) && id == model.Id;

    /// <summary>Pins the model in use to the soul, or (clicked again) undoes that pin.</summary>
    private void PinModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        var soul = _souls.Active;
        if (soul is null) { SetStatus("No soul selected to bind"); return; }
        if (_models.Active is null) { SetStatus("No model loaded to bind"); return; }

        var name = DisplaySoulName(soul.Name);
        if (IsPinnedHere(soul))
        {
            _settings.SoulModelBindings.Remove(soul.Name);
            SetStatus($"Unpinned: choosing {name} no longer switches to {_models.Active.DisplayName}.");
        }
        else
        {
            _settings.SoulModelBindings[soul.Name] = _models.Active.Id;
            SetStatus($"Pinned {_models.Active.DisplayName} to {name}");
        }
        _saveSettings();
        UpdateBoundModelLabel(soul);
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
        if (!_models.SupportsListing && _models.Models.Count == 0) { SetStatus("No models found. Check your models folder in Settings."); return; }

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

        // Crash-flag write/delete happens inside LoadModelAsync: covers every load path.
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
                SetStatus("The graphics card wasn't available, so the model runs on the processor (slower, but working).");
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
                // Auto mode ignores GpuMode entirely: it must be turned off too,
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
        else if (e.Key == Key.Escape && CancelListening()) e.Handled = true;
        // Esc also ends a hands-free conversation (first, so stopping the voice doesn't start listening again)
        else if (e.Key == Key.Escape && _isIdle && _voiceOut?.IsSpeaking == true) { e.Handled = true; EndHandsFree("Hands-free conversation ended."); StopSpeaking(); }
        else if (e.Key == Key.Escape && !_isIdle)
        {
            e.Handled = true;
            EndHandsFree("Hands-free conversation ended.");
            StopBtn_Click(null, new RoutedEventArgs());
        }
    }

    private void InputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (_isIdle && (_modelLoaded || IsCommandText(InputBox.Text))) SendMessage();
        }
    }

    private void SendBtn_Click(object? sender, RoutedEventArgs e) => SendMessage();

    // ── Inline bubble actions (Copy / Regenerate) ───────────────────────────

    // The one bubble currently wired for Regenerate: always the most recent finished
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

        // Tool activity pills can end up after the reply bubble in the list: AgentRunner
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
        StopSpeaking();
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
        SetStatus($"Saved as {file.Name}");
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
            sb.AppendLine($"TalkBuddy conversation, {DateTime.Now:yyyy-MM-dd HH:mm}");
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
            var said = bubble.Content.Trim();
            if (bubble.UserPictures is { Count: > 0 } shown)
                said = ((shown.Count == 1 ? "[shared a picture]" : $"[shared {shown.Count} pictures]") + "\n" + said).Trim();
            if (markdown)
            {
                sb.AppendLine($"**{speaker}:**");
                sb.AppendLine(said);
            }
            else
            {
                sb.AppendLine($"{speaker}:");
                sb.AppendLine(said);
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

    // Tool windows are ordinary windows (Helpers/ToolWindows): one of each, never modal, so the
    // chat and every other window stay usable while they're open. Opening one that's already open
    // brings it to the front.
    private SettingsWindow? _settingsWin;
    private SetupWindow? _setupWin;
    private NotesWindow? _memoryWin;
    private AboutWindow? _aboutWin;
    private bool _backendSwapPending, _modelRefreshPending;

    private void SetupBtn_Click(object? sender, RoutedEventArgs e) => OpenSetup();

    /// <summary>The dependency checker (Settings > Diagnostics, the Welcome window, the More menu).</summary>
    internal void OpenSetup()
    {
        if (Helpers.ToolWindows.Bring(_setupWin)) return;
        var win = new SetupWindow(_settings) { OpenSettingsRequested = section => OpenSettings(section) };
        _setupWin = win;
        win.Closed += (_, _) => { if (ReferenceEquals(_setupWin, win)) _setupWin = null; };
        Helpers.ToolWindows.Show(win, this);
    }

    private void MemoryBtn_Click(object? sender, RoutedEventArgs e) => OpenMemory();

    /// <summary>
    /// "What I remember". With a draft ("Remember this"), the text becomes a new note; if Memory is
    /// already open with an unsaved edit, that edit is kept and the status line says so.
    /// </summary>
    internal void OpenMemory(string? draft = null)
    {
        if (Helpers.ToolWindows.Bring(_memoryWin))
        {
            if (draft is not null && !_memoryWin!.TryStartDraft(draft))
                SetStatus("Memory has a note you haven't saved yet. Save or discard it, then choose Remember this again.");
            return;
        }
        var win = new NotesWindow(_notes, draft, _memory, _souls.Active?.Name);
        _memoryWin = win;
        win.Closed += (_, _) => { if (ReferenceEquals(_memoryWin, win)) _memoryWin = null; };
        Helpers.ToolWindows.Show(win, this);
    }

    private void HowToBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (Helpers.ToolWindows.Bring(_howToWin)) return;
        _howToWin = new HowToWindow(TryUseStarterPrompt);
        _howToWin.Closed += (_, _) => _howToWin = null;
        Helpers.ToolWindows.Show(_howToWin, this);
    }

    private void AboutBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (Helpers.ToolWindows.Bring(_aboutWin)) return;
        var win = new AboutWindow();
        _aboutWin = win;
        win.Closed += (_, _) => { if (ReferenceEquals(_aboutWin, win)) _aboutWin = null; };
        Helpers.ToolWindows.Show(win, this);
    }

    private void SettingsBtn_Click(object? sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>Settings, optionally on one section ("ToolsSection"...). Stays open beside the chat.</summary>
    internal void OpenSettings(string? section = null)
    {
        if (Helpers.ToolWindows.Bring(_settingsWin))
        {
            if (section is not null) _settingsWin!.ShowSection(section);
            return;
        }
        var win = new SettingsWindow(_settings) { OpenSetupRequested = OpenSetup };
        if (section is not null) win.ShowSection(section);
        _settingsWin = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWin, win)) _settingsWin = null;
            if (win.Saved) ApplySavedSettings(win.BackendTypeChanged);
        };
        Helpers.ToolWindows.Show(win, this);
    }

    private void ApplySavedSettings(bool backendTypeChanged)
    {
        OnlineFeaturesBtn.IsVisible = !_settings.OfflineMode;
        ApplyAnimationSetting();

        // Only tear down and rebuild the backend when its architecture actually changed
        // (built-in, classic, Ollama, llama.cpp). Everything else (GPU mode, context size, theme,
        // tool settings) used to unconditionally dispose the loaded model here, silently
        // breaking an in-progress conversation over a completely unrelated setting change.
        // Re-selecting the same model in the picker already forces a fresh load if someone
        // wants a load-time setting (GPU mode, context size) applied immediately.
        if (backendTypeChanged) _backendSwapPending = true;
        _modelRefreshPending = true;
        if (!ModelIsFree && _backendSwapPending)
            SetStatus("Settings saved. The new chat engine takes over when the current work finishes.");
        ApplyPendingSettings();
        _setupWin?.Recheck();
    }

    /// <summary>
    /// Settings that touch the chat model (a new engine, the model list) wait until nothing is
    /// using the model, now that Settings can be saved while a reply is being written.
    /// Called from <see cref="UpdateChatAvailability"/> whenever that changes.
    /// </summary>
    private void ApplyPendingSettings()
    {
        if ((!_backendSwapPending && !_modelRefreshPending) || !ModelIsFree) return;
        bool swap = _backendSwapPending;
        _backendSwapPending = _modelRefreshPending = false;
        if (swap) ReplaceBackend();
        _ = RefreshModelsAsync();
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

    private void WireToolConfirmations()
    {
        _agentRunner.ConfirmWrite = ConfirmToolAsync;
        _gbnfRunner.ConfirmWrite  = ConfirmToolAsync;
    }

    /// <summary>Asks before a tool changes files. Both runners call this from their own thread.</summary>
    private Task<bool> ConfirmToolAsync(string toolName, string path, string contentPreview, string? caution)
    {
        var tcs = new TaskCompletionSource<bool>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var dlg    = new ToolConfirmDialog(toolName, path, contentPreview, caution);
                _openToolConfirm = dlg;
                var result = await dlg.ShowDialog<bool?>(this) == true;
                if (ReferenceEquals(_openToolConfirm, dlg)) _openToolConfirm = null;
                tcs.SetResult(result);
            }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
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
        RefreshThinkChip();
        RefreshPinText();
        SetChatContext(_souls.Active?.Name ?? "", _models.Active?.DisplayName ?? "");
        // _modelLoaded can flip outside the send/receive cycle (Settings save, model switch,
        // InitAsync): UpdateStatus already runs at every one of those points, so re-check
        // here too or the ↺ icon can sit visible on a bubble after the model's gone.
        RefreshBubbleActions();

        // LLM was unloaded by Image Studio (Low VRAM swap): show paused state
        if (_modelLoaded && _backend is ILocalModelBackend { IsModelLoaded: false })
        {
            SetStatus("Chat is resting to make room for pictures. Send a message to wake it; the first reply may take a little longer.");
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
        // Ignore events caused by content growing (new tokens): only track user-initiated scrolls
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

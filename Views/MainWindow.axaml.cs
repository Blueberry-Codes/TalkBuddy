using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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
    private readonly ConversationStore _store = new();
    private ILLMBackend _backend;
    private HowToWindow? _howToWin;
    private readonly ToolExecutor    _toolExecutor;
    private readonly AgentRunner     _agentRunner;
    private readonly GbnfAgentRunner _gbnfRunner;

    private readonly ObservableCollection<ChatBubbleVM> _bobbles = [];
    private readonly ObservableCollection<ConversationItemVM> _allConvos = [];
    private readonly ObservableCollection<ConversationItemVM> _filteredConvos = [];
    private readonly ImageGenService _imgGen = new();

    private ConversationRecord? _currentConvo;
    private CancellationTokenSource? _cts;
    private bool _isIdle = true;
    private bool _modelLoaded = false;
    private bool _suppressConvoChange = false;
    private bool _loadingConversation = false;
    private bool _userScrolled = false;
    private bool _wasStopped = false;
    private int _tokenCount;
    private DateTime _genStart;

    public MainWindow()
    {
        InitializeComponent();

        _settings     = AppSettings.Load();
        _chat         = new ChatService();
        _souls        = new SoulManager();
        _backend      = BackendFactory.Create(_settings);
        _toolExecutor = new ToolExecutor(_settings);
        _agentRunner  = new AgentRunner(_settings, _toolExecutor);
        _gbnfRunner   = new GbnfAgentRunner(_backend as LLamaSharpBackend, _toolExecutor, _settings);
        WireAgentRunner();
        WireGbnfRunner();

        if (_backend is LLamaSharpBackend llm)
            llm.OnLoadStatus += s => Dispatcher.UIThread.Post(() => SetStatus(s));

        _models = new ModelManager(_backend);

        BubbleList.ItemsSource = _bobbles;
        SendBtn.IsEnabled = false;
        ConvoList.ItemsSource = _filteredConvos;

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
            AutoSaveConversation();
            _settings.WindowWidth       = Width;
            _settings.WindowHeight      = Height;
            _settings.HasWindowPosition = true;
            _settings.WindowX           = Position.X;
            _settings.WindowY           = Position.Y;
            _settings.Save();
            _imgGen.Dispose();
            _howToWin?.Close();
        };

        LoadSouls();
        _ = InitAsync();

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
        _settings.Save();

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
        SoulPickerBtn.Content = $"🧠 {soul.Name} ▼";
    }

    private async Task InitAsync()
    {
        SetStatus("Scanning models…");
        await RefreshModelsAsync();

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
        else if (_backend is LLamaSharpBackend && !string.IsNullOrEmpty(_settings.LastModelPath))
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

        if (_backend is not LLamaSharpBackend)
        {
            _modelLoaded = true;
            SendBtn.IsEnabled = true;
        }

        UpdateStatus();
    }

    // ── Soul ────────────────────────────────────────────────────────────────

    private void ApplySoul(SoulPreset soul)
    {
        _souls.SetActive(soul);
        _settings.LastSoulName = soul.Name;
        _settings.Save();
        _chat.SetSystemPrompt(soul.SystemPrompt);
        UpdateCurrentSoulLabel(soul);
        UpdateStatus();
        UpdateBoundModelLabel(soul);

        if (_settings.SoulModelBindings.TryGetValue(soul.Name, out var boundId))
        {
            var model = _models.Models.FirstOrDefault(m => m.Id == boundId);
            if (model is not null && model.Id != _models.Active?.Id)
            {
                _models.SetActive(model);
                SetModelDisplay(model);

                if (_backend is LLamaSharpBackend)
                    _ = LoadModelAsync(model, preserveConversation: true);
                else
                {
                    _settings.OllamaModel = model.Id;
                    _settings.Save();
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
        _settings.Save();
        UpdateBoundModelLabel(soul);
        SetStatus($"📌 Bound {_models.Active.DisplayName} → {soul.Name}");
    }

    private async void SoulPickerBtn_Click(object? sender, RoutedEventArgs e)
    {
        var dlg = new SoulPickerWindow(
            _souls.Souls,
            _settings.FavoriteSouls,
            _souls.Active?.Name,
            () => _settings.Save());
        var selected = await dlg.ShowDialog<SoulPreset?>(this);
        if (selected is not null)
            ApplySoul(selected);
    }

    private void SoulForgeBtn_Click(object? sender, RoutedEventArgs e)
    {
        var soulsDir = Path.Combine(AppContext.BaseDirectory, "Souls");
        var forge = new SoulForgeWindow(soulsDir, onPreview: previewSoul =>
        {
            if (previewSoul is not null)
            {
                _chat.SetSystemPrompt(previewSoul.SystemPrompt);
                SetChatContext($"[Preview] {previewSoul.Name}", _models.Active?.DisplayName ?? "");
            }
            else
            {
                var active = _souls.Active;
                if (active is not null) _chat.SetSystemPrompt(active.SystemPrompt);
                UpdateStatus();
            }
        });
        forge.Show(this);
        forge.Closed += (_, _) => { LoadSouls(); UpdateStatus(); };
    }

    private async void SoulManagerBtn_Click(object? sender, RoutedEventArgs e)
    {
        var soulsDir = Path.Combine(AppContext.BaseDirectory, "Souls");
        var dlg = new SoulManagerWindow(soulsDir, _settings.FavoriteSouls, _settings.LockedSouls, () => _settings.Save());
        var selected = await dlg.ShowDialog<SoulPreset?>(this);
        LoadSouls();
        if (selected is not null)
            ApplySoul(selected);
    }

    // ── Model ───────────────────────────────────────────────────────────────

    private async Task RefreshModelsAsync()
    {
        RefreshModelsBtn.IsEnabled = false;
        await _models.RefreshAsync();
        SetModelDisplay(_models.Active);
        RefreshModelsBtn.IsEnabled = true;

        if (_backend is not LLamaSharpBackend)
        {
            _modelLoaded = true;
            SendBtn.IsEnabled = _isIdle;
        }

        UpdateStatus();
    }

    private async void RefreshModelsBtn_Click(object? sender, RoutedEventArgs e)
        => await RefreshModelsAsync();

    private async void ModelPickerBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        if (!_models.SupportsListing && _models.Models.Count == 0) { SetStatus("No models found — check your Models Folder in Settings"); return; }

        var win = new ModelPickerWindow(
            _models.Models,
            _settings.FavoriteChatModels,
            _models.Active?.Id,
            () => _settings.Save(),
            "Select Model",
            toolsActive: _settings.ToolsEnabled && !string.IsNullOrWhiteSpace(_settings.WorkspaceFolder));

        var result = await win.ShowDialog<ModelInfo?>(this);
        if (result == null) return;

        _models.SetActive(result);
        SetModelDisplay(result);

        if (_backend is LLamaSharpBackend)
            _ = LoadModelAsync(result);
        else
        {
            _settings.OllamaModel = result.Id;
            _settings.Save();
            UpdateStatus();
        }
    }

    private void SetModelDisplay(ModelInfo? model)
    {
        ModelPickerBtn.Content = model is not null
            ? AppHelpers.TruncateName(model.DisplayName) + " ▼"
            : "Select Model ▼";
    }

    private async Task LoadModelAsync(ModelInfo model, bool preserveConversation = false)
    {
        if (_backend is not LLamaSharpBackend llm) return;

        AutoSaveConversation();
        if (!preserveConversation)
        {
            _currentConvo = null;
            _chat.ClearHistory();
            _bobbles.Clear();
        }
        _modelLoaded = false;
        SendBtn.IsEnabled = false;

        // Crash-flag write/delete happens inside LoadModelAsync — covers every load path.
        using var cts = new CancellationTokenSource();
        await llm.LoadModelAsync(model.Id, cts.Token);

        if (llm.IsModelLoaded)
        {
            _settings.LastModelPath = model.Id;
            _settings.Save();
            _modelLoaded = true;
            SendBtn.IsEnabled = true;
            if (llm.CpuFallbackActive)
                SetStatus("⚠ GPU unavailable — model loaded on CPU (slower, but working)");
        }
        else if (llm.LastLoadException is { } loadEx)
        {
            var dlg = new ModelLoadErrorDialog(loadEx, Path.GetFileName(model.Id),
                _settings.GpuModeAuto ? "Auto" : _settings.GpuMode);
            var switchToCpu = await dlg.ShowDialog<bool?>(this);
            if (switchToCpu == true)
            {
                // Auto mode ignores GpuMode entirely — it must be turned off too,
                // or the retry repeats the exact same strategy that just failed.
                _settings.GpuModeAuto = false;
                _settings.GpuMode = "CPU";
                _settings.Save();
                SetStatus("Switching to CPU mode, retrying…");
                await llm.LoadModelAsync(model.Id);
                if (llm.IsModelLoaded)
                {
                    _settings.LastModelPath = model.Id;
                    _settings.Save();
                    _modelLoaded = true;
                    SendBtn.IsEnabled = true;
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

    private async void SendMessage(string? textOverride = null)
    {
        var text = textOverride ?? InputBox.Text?.Trim();
        if (string.IsNullOrEmpty(text) || !_isIdle || !_modelLoaded) return;

        // If Image Studio borrowed the GPU memory (Low VRAM swap), reload the LLM before chatting
        if (_backend is LLamaSharpBackend llmReload && !llmReload.IsModelLoaded
            && !string.IsNullOrEmpty(_settings.LastModelPath))
        {
            _isIdle = false;
            SetSendingState(true);
            SetStatus("Reloading chat model…");
            bool ok = false;
            try
            {
                await llmReload.LoadModelAsync(_settings.LastModelPath);
                ok = true;
            }
            catch (Exception ex)
            {
                SetStatus($"Failed to reload model: {ex.Message}");
            }
            if (!ok)
            {
                // Regenerated text isn't in the InputBox — put it there so it isn't lost
                if (textOverride is not null && string.IsNullOrEmpty(InputBox.Text))
                    InputBox.Text = textOverride;
                _isIdle = true;
                SetSendingState(false);
                return; // text still in InputBox — user can try again
            }
            _isIdle = true;

            // Sync model picker + header — this reload was triggered implicitly (not via picker)
            // so _models.Active may be stale or null.
            var reloaded = _models.Models.FirstOrDefault(m => m.Id == _settings.LastModelPath);
            if (reloaded != null && _models.Active?.Id != reloaded.Id)
            {
                _models.SetActive(reloaded);
                SetModelDisplay(reloaded);
            }
            UpdateStatus();
        }

        if (textOverride is null) InputBox.Clear();
        _isIdle = false;
        _userScrolled = false;
        _wasStopped = false;
        _tokenCount = 0;
        _genStart = DateTime.UtcNow;
        SetSendingState(true);

        _chat.AddUserMessage(text);
        _bobbles.Add(new ChatBubbleVM { Role = MessageRole.User, Content = text });

        var streamBubble  = new ChatBubbleVM { Role = MessageRole.Assistant, IsStreaming = true };
        bool bubbleInList = false;

        void EnsureBubbleVisible()
        {
            if (bubbleInList) return;
            _bobbles.Add(streamBubble);
            ScrollToBottom();
            bubbleInList = true;
        }

        _cts = new CancellationTokenSource();
        var history = _chat.GetHistory().ToList();
        var ct = _cts.Token;

        void OnThinkingComplete(string thinkText) => Dispatcher.UIThread.Post(() =>
            streamBubble.ThinkingContent = thinkText);

        void OnToken(string token) => Dispatcher.UIThread.Post(() =>
        {
            EnsureBubbleVisible();
            _tokenCount++;
            streamBubble.Content += token;

            var elapsed = (DateTime.UtcNow - _genStart).TotalSeconds;
            if (elapsed > 0.5 && _tokenCount > 3)
                SetStatus($"Generating… {_tokenCount / elapsed:F1} tok/s");

            ScrollToBottom();
        });

        void OnError(string err) => Dispatcher.UIThread.Post(() =>
        {
            _wasStopped = false;
            EnsureBubbleVisible();
            var partial = streamBubble.Content.Trim();
            streamBubble.Content = string.IsNullOrEmpty(partial)
                ? $"[Error: {err}]"
                : partial + $"\n\n[Error: {err}]";
            streamBubble.IsStreaming = false;
            _isIdle = true;
            _cts?.Dispose();
            _cts = null;
            SetSendingState(false);
        });

        void OnComplete(string finalText) => Dispatcher.UIThread.Post(() =>
        {
            var stopped = _wasStopped;
            _wasStopped = false;

            if (string.IsNullOrWhiteSpace(finalText))
            {
                _bobbles.Remove(streamBubble);
                streamBubble.IsStreaming = false;
                _isIdle = true;
                _cts?.Dispose();
                _cts = null;
                SetSendingState(false);
            }
            else
            {
                EnsureBubbleVisible();
                streamBubble.Content = finalText;
                if (stopped) streamBubble.IsStopped = true;
                FinishStream(streamBubble, finalText);
            }
        });

        void OnToolActivity(string summary) => Dispatcher.UIThread.Post(() =>
        {
            _bobbles.Add(new ChatBubbleVM
            {
                IsToolActivity = true,
                ToolSummary    = summary
            });
            ScrollToBottom();
        });

        // ── Route: GBNF (LLamaSharp in-process) → OpenAI-SDK agent (Ollama/llama.cpp) → direct inference ──
        if (_gbnfRunner.IsActive)
        {
            _gbnfRunner.OnToken            += OnToken;
            _gbnfRunner.OnError            += OnError;
            _gbnfRunner.OnComplete         += OnComplete;
            _gbnfRunner.OnThinkingComplete += OnThinkingComplete;
            _gbnfRunner.OnToolActivity     += OnToolActivity;

            _ = _gbnfRunner.RunAsync(history, _models.Active, ct).ContinueWith(_ =>
            {
                _gbnfRunner.OnToken            -= OnToken;
                _gbnfRunner.OnError            -= OnError;
                _gbnfRunner.OnComplete         -= OnComplete;
                _gbnfRunner.OnThinkingComplete -= OnThinkingComplete;
                _gbnfRunner.OnToolActivity     -= OnToolActivity;
            });
        }
        else if (_agentRunner.IsActive)
        {
            EnsureBubbleVisible(); // streaming agent — add upfront so thinking cursor is visible
            _agentRunner.OnToken            += OnToken;
            _agentRunner.OnError            += OnError;
            _agentRunner.OnComplete         += OnComplete;
            _agentRunner.OnThinkingComplete += OnThinkingComplete;
            _agentRunner.OnToolActivity     += OnToolActivity;

            _ = _agentRunner.RunAsync(history, _models.Active, ct).ContinueWith(_ =>
            {
                _agentRunner.OnToken            -= OnToken;
                _agentRunner.OnError            -= OnError;
                _agentRunner.OnComplete         -= OnComplete;
                _agentRunner.OnThinkingComplete -= OnThinkingComplete;
                _agentRunner.OnToolActivity     -= OnToolActivity;
            });
        }
        else
        {
            EnsureBubbleVisible(); // direct inference — add upfront to show thinking cursor during long waits
            _backend.OnToken            += OnToken;
            _backend.OnError            += OnError;
            _backend.OnComplete         += OnComplete;
            _backend.OnThinkingComplete += OnThinkingComplete;

            _ = _backend.SendAsync(history, ct).ContinueWith(_ =>
            {
                _backend.OnToken            -= OnToken;
                _backend.OnError            -= OnError;
                _backend.OnComplete         -= OnComplete;
                _backend.OnThinkingComplete -= OnThinkingComplete;
            });
        }
    }

    private void FinishStream(ChatBubbleVM bubble, string finalContent)
    {
        bubble.IsStreaming = false;
        _chat.AddAssistantMessage(finalContent);
        _isIdle = true;
        _cts?.Dispose();
        _cts = null;
        SetSendingState(false);
        AutoSaveConversation();
        SelectCurrentInSidebar();
    }

    private void StopBtn_Click(object? sender, RoutedEventArgs e)
    {
        _wasStopped = true;
        _cts?.Cancel();
    }

    private void RegenerateResponse()
    {
        if (!_isIdle || !_modelLoaded) return;

        // Remove the last exchange from history; returns the user text to re-send
        var userText = _chat.RemoveLastExchange();
        if (string.IsNullOrEmpty(userText)) return;

        // Remove trailing bubbles back through that user message (assistant reply,
        // any tool pills, and the user bubble itself) — SendMessage re-adds the user bubble
        while (_bobbles.Count > 0)
        {
            var last = _bobbles[^1];
            _bobbles.RemoveAt(_bobbles.Count - 1);
            if (last.IsUser) break;
        }

        SendMessage(userText);
    }

    // ── Inline bubble actions (Copy / Regenerate) ───────────────────────────

    // The one bubble currently wired for Regenerate — always the most recent finished
    // assistant reply. Tracked so its event subscription can be cleanly torn down before
    // the next bubble takes over (or when nothing should be regenerable anymore).
    private ChatBubbleVM? _regenerableBubble;

    private void RefreshBubbleActions()
    {
        if (_regenerableBubble is not null)
        {
            _regenerableBubble.CanRegenerate = false;
            _regenerableBubble.RegenerateRequested -= RegenerateResponse;
            _regenerableBubble = null;
        }

        if (!_isIdle || !_modelLoaded || _bobbles.Count == 0) return;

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
        AutoSaveConversation();
        _currentConvo = null;
        _chat.ClearHistory();
        _bobbles.Clear();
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
        if (messages.Count == 0) return;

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
        }

        _currentConvo.ModelName = _models.Active?.DisplayName ?? _currentConvo.ModelName;
        _currentConvo.SoulName  = _souls.Active?.Name ?? _currentConvo.SoulName;
        _currentConvo.Messages  = _chat.GetHistory().ToList();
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
            AutoSaveConversation();

            var records = _store.LoadAll();
            var record = records.FirstOrDefault(r => r.Id == vm.Id);
            if (record is null) return;

            _currentConvo = record;
            _chat.LoadHistory(record.Messages);

            var soul = _souls.FindByName(record.SoulName);
            if (soul is not null)
            {
                _souls.SetActive(soul);
                _settings.LastSoulName = soul.Name;
                _settings.Save();
                UpdateCurrentSoulLabel(soul);
            }

            _bobbles.Clear();
            foreach (var msg in record.Messages.Where(m => m.Role != MessageRole.System))
            {
                _bobbles.Add(new ChatBubbleVM { Role = msg.Role, Content = msg.Content });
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
        SetStatus("Conversation copied to clipboard");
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
        }

        return sb.ToString();
    }

    // ── Tools toggle ────────────────────────────────────────────────────────

    private void ToolsToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ToolsEnabled = !_settings.ToolsEnabled;
        _settings.Save();
        UpdateToolsBtn();
    }

    private void UpdateToolsBtn()
    {
        var on = _settings.ToolsEnabled;
        ToolsToggleBtn.Content = on ? "🛠 Tools ON" : "🛠 Tools";
        ToolsToggleBtn.Theme   = on
            ? (Avalonia.Styling.ControlTheme)Application.Current!.Resources["AccentBtn"]!
            : (Avalonia.Styling.ControlTheme)Application.Current!.Resources["DarkBtn"]!;
    }

    // ── Simplified mode ─────────────────────────────────────────────────────

    private void SimplifiedToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.SimplifiedMode = !_settings.SimplifiedMode;
        _settings.Save();
        ApplySimplifiedMode(_settings.SimplifiedMode);
    }

    private void ApplySimplifiedMode(bool simplified)
    {
        SidebarBorder.IsVisible    = !simplified;
        SidebarDivider.IsVisible   = !simplified;
        ModelPickerPanel.IsVisible = !simplified;

        ContentGrid.ColumnDefinitions[0].Width = simplified ? new GridLength(0) : new GridLength(200);
        ContentGrid.ColumnDefinitions[1].Width = simplified ? new GridLength(0) : new GridLength(1);

        SimplifiedToggleBtn.Content = simplified ? "⊞ Full View" : "⊟ Simplify";
    }

    // ── Legacy soul editor (kept for direct keyboard shortcut access) ─────────
    // SoulManagerBtn_Click and SoulForgeBtn_Click above are the primary entry points.

    // ── Image Gen ───────────────────────────────────────────────────────────

    private void ImageGenBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        var win = new ImageGenWindow(_settings, _backend as LLamaSharpBackend, _imgGen);
        win.Show(this);
    }

    // ── Settings ────────────────────────────────────────────────────────────

    private void SetupBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new SetupWindow(_settings);
        win.Show(this);
    }

    private void HowToBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_howToWin is not null) { _howToWin.Activate(); return; }
        _howToWin = new HowToWindow();
        _howToWin.Closed += (_, _) => _howToWin = null;
        _howToWin.Show();
    }

    private async void AboutBtn_Click(object? sender, RoutedEventArgs e)
    {
        await new AboutWindow().ShowDialog(this);
    }

    private async void SettingsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isIdle) return;
        var oldBackendType = _settings.BackendType;
        var win = new SettingsWindow(_settings);
        if (await win.ShowDialog<bool?>(this) == true)
        {
            OnlineFeaturesBtn.IsVisible = !_settings.OfflineMode;

            // Only tear down and rebuild the backend when its architecture actually changed
            // (LLamaSharp/Ollama/llama.cpp). Everything else — GPU mode, context size, theme,
            // tool settings — used to unconditionally dispose the loaded model here, silently
            // breaking an in-progress conversation over a completely unrelated setting change.
            // Re-selecting the same model in the picker already forces a fresh load if someone
            // wants a load-time setting (GPU mode, context size) applied immediately.
            if (_settings.BackendType != oldBackendType)
            {
                if (_backend is LLamaSharpBackend old) old.Dispose();
                _backend = BackendFactory.Create(_settings);
                if (_backend is LLamaSharpBackend llm)
                    llm.OnLoadStatus += s => Dispatcher.UIThread.Post(() => SetStatus(s));

                _gbnfRunner.SetBackend(_backend as LLamaSharpBackend);
                _models.SetBackend(_backend);
                _modelLoaded = false;
                SendBtn.IsEnabled = false;
            }

            _ = RefreshModelsAsync();
        }
    }

    // ── Agent runner wiring ────────────────────────────────────────────────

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
                    var result = await dlg.ShowDialog<bool?>(this) == true;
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
                    var result = await dlg.ShowDialog<bool?>(this) == true;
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
        SendBtn.IsEnabled     = !sending && _modelLoaded;
        ImageGenBtn.IsEnabled = !sending;
        StopBtn.IsVisible     = sending;
        RefreshBubbleActions();
        if (!sending) UpdateStatus();
        else SetStatus("Thinking…");
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void SetChatContext(string soul, string model, bool historical = false)
    {
        var parts = new[] { soul, model }.Where(s => !string.IsNullOrEmpty(s));
        var label = string.Join("  ·  ", parts);
        if (string.IsNullOrEmpty(label))
            ChatContextLabel.Text = "—";
        else
            ChatContextLabel.Text = historical ? $"📜 {label}  (historical)" : $"🧠 {label}";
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
        if (_modelLoaded && _backend is LLamaSharpBackend { IsModelLoaded: false })
        {
            SetStatus("💤 Chat model paused — type a message to reload");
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
            _                      => "?"
        };
        SetStatus($"{backendLabel} · {modelName} · {soulName}");
    }

    // ── Online Features ────────────────────────────────────────────────────

    private void OnlineFeaturesBtn_Click(object? sender, RoutedEventArgs e)
    {
        var dir           = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var companionPath = Path.Combine(dir, "TalkBuddyOnline.exe");

        if (!File.Exists(companionPath))
        {
            SetStatus("TalkBuddy Online not found. Install the full package to access online features.");
            return;
        }

        Process.Start(new ProcessStartInfo(companionPath) { UseShellExecute = true });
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

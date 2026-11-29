using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TalkBuddy.Backends;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class ImageGenWindow : Window
{
    private readonly ImageGenService    _imgGen;
    private readonly bool               _ownsImgGen;
    private readonly AppSettings        _settings;
    private ILocalModelBackend? _llmBackend;
    private readonly Func<bool> _chatBusy;
    private readonly Action _saveSettings;
    private readonly Action _reloadSettings;
    private bool _enhancing;
    private bool _reloadingChat;
    public bool IsUsingInference => _busy || _enhancing || _reloadingChat || _motionBusy;
    public bool IsClosed { get; private set; }
    public event Action? InferenceStateChanged;
    public void CancelInference() { _generateCts?.Cancel(); _enhanceCts?.Cancel(); _motion?.CancelWork(); }

    // ── Bring to life (video) ─────────────────────────────────────────────

    private MotionWindow? _motion;
    private bool _motionBusy;

    /// <summary>Why painting must wait for other work on the graphics card (the Video Studio), or null.</summary>
    public Func<string?>? OtherGpuWork { get; set; }

    /// <summary>Opens the Video Studio, optionally with a picture to start from (set by the main window).</summary>
    public Action<string?>? OpenVideoStudioRequested { get; set; }

    /// <summary>The album button: the whole album (the Album window). Without it, the folder opens in Explorer.</summary>
    public Action? OpenAlbumRequested { get; set; }

    /// <summary>"Ask about it" under a finished picture: it goes into the chat message.</summary>
    public Action<string>? AskAboutRequested
    {
        get => _askAboutRequested;
        set { _askAboutRequested = value; AskAboutBtn.IsVisible = value is not null; }
    }
    private Action<string>? _askAboutRequested;

    /// <summary>Something in the album changed elsewhere (the Album window deleted a picture): look again.</summary>
    public void AlbumChangedElsewhere() { if (!IsClosed) RefreshAlbum(); }

    /// <summary>
    /// "enhance": the main window rewrites the prompt with the chat model and the soul (Settings > Pictures), sized for
    /// the picture model. Gets the prompt, the model's make-up and a progress line; gives the text, the soul's name
    /// (null for the neutral writer) and, when nothing was written, why.
    /// </summary>
    public Func<string, ModelArchInfo, Action<string>, CancellationToken, Task<(string? Text, string? Writer, string? Note)>>? EnhanceRequested { get; set; }

    /// <summary>The Video Studio needs the card: let go of this Lightbox's picture engine (never mid-picture).</summary>
    public void ReleaseEngineForVideo()
    {
        if (!IsUsingInference) _imgGen.ReleaseEngine();
    }

    private void VideoStudioBtn_Click(object? sender, RoutedEventArgs e) => OpenVideoStudioRequested?.Invoke(null);

    /// <summary>"Video Studio" under a finished picture: the studio opens with this picture to start from.</summary>
    private void PictureToVideoStudioBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastBitmap is null) { OpenVideoStudioRequested?.Invoke(null); return; }
        try
        {
            string path;
            if (_createSavedPath is { } saved && File.Exists(saved) && ReferenceEquals(_lastBitmap, _createBitmap)) path = saved;
            else
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Temp");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, $"lightbox-picture-{DateTime.Now:HHmmss}.png");
                _lastBitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            OpenVideoStudioRequested?.Invoke(path);
        }
        catch (Exception ex) { ImgStatus.Text = "Couldn't hand the picture over: " + ex.Message; }
    }

    /// <summary>"Ask about it": the picture on the print goes into the chat message.</summary>
    private void AskAboutBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastBitmap is null || AskAboutRequested is not { } ask) return;
        try
        {
            string path;
            if (ReferenceEquals(_lastBitmap, _createBitmap) && _createSavedPath is { } saved && File.Exists(saved)) path = saved;
            else if (_editSavedPath is { } edited && File.Exists(edited) && !ReferenceEquals(_lastBitmap, _createBitmap)) path = edited;
            else
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Temp");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, "ask-about-picture.png");
                _lastBitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            ask(path);
            ImgStatus.Text = "The picture is in your chat message. Ask anything about it there.";
        }
        catch (Exception ex) { ImgStatus.Text = "Couldn't hand the picture over: " + ex.Message; }
    }

    private void BringToLifeBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (Helpers.ToolWindows.Bring(_motion)) return;
        if (_busy || _lastBitmap is null) return;
        string source;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Temp");
            Directory.CreateDirectory(dir);
            source = Path.Combine(dir, "bring-to-life-source.png");
            _lastBitmap.Save(source, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        catch (Exception ex) { ImgStatus.Text = "Couldn't prepare the picture: " + ex.Message; return; }

        var motion = new MotionWindow(_settings, source, _saveSettings, PrepareGpuForVideoAsync, busy =>
        {
            _motionBusy = busy;
            InferenceStateChanged?.Invoke();
            RefreshChatAvailability();
        }, GenerationsFolderPath)
        {
            GetHelperFilesRequested = CanGetHelperFiles?.Invoke() == true ? GetHelperFilesRequested : null,
        };
        _motion = motion;
        // An ordinary window, so the Lightbox stays usable while a clip is made (it won't paint
        // while the video has the graphics card; Generate says so)
        motion.Closed += (_, _) =>
        {
            if (ReferenceEquals(_motion, motion)) _motion = null;
            if (!IsClosed) RefreshAlbum();
        };
        Helpers.ToolWindows.Show(motion, this);
    }

    /// <summary>
    /// Video needs the whole graphics card: stop the Lightbox's picture engine, and pause the chat model
    /// (it comes back when the Lightbox closes, the same as after a Low VRAM picture).
    /// </summary>
    private async Task PrepareGpuForVideoAsync()
    {
        // Never mid-work: letting go of the engine (or the chat model) under a running job breaks it, and with the
        // classic engine can take TalkBuddy down. Bring to life shows the reason and waits.
        if (_busy || _enhancing || _reloadingChat)
            throw new InvalidOperationException("The Lightbox is busy. Press Bring to life again when it's done.");
        if (_chatBusy())
            throw new InvalidOperationException("Chat is replying. Press Bring to life again when the reply has finished.");
        if (OtherGpuWork?.Invoke() is { } other)
            throw new InvalidOperationException(other);
        _imgGen.ReleaseEngine();
        // Video needs the whole card, so the chat model pauses unless Settings say Never.
        if (_llmBackend?.IsModelLoaded == true && _settings.PauseChatWhilePainting != "Never")
        {
            await Task.Run(() => _llmBackend.UnloadModel());
            _llmWasUnloadedThisSession = true;
        }
    }
    public void SetChatBackend(ILocalModelBackend? backend)
    {
        if (IsUsingInference)
        {
            // Busy right now: remember it and switch as soon as the current work ends, so the
            // studio never keeps (or later reloads into) a backend MainWindow already disposed.
            _pendingBackend = backend;
            _hasPendingBackend = true;
            return;
        }
        _hasPendingBackend = false;
        _pendingBackend = null;
        _llmBackend = backend;
        _llmWasUnloadedThisSession = false;
        RefreshChatAvailability();
    }
    private ILocalModelBackend? _pendingBackend;
    private bool _hasPendingBackend;

    private void ApplyPendingBackend()
    {
        if (_hasPendingBackend && !IsUsingInference) SetChatBackend(_pendingBackend);
    }

    private bool _busy;
    private bool _advancedOpen;
    private bool _simpleMode;
    private bool _loading; // suppress toggle events during LoadControls
    private string? _cnImagePath;
    private CancellationTokenSource? _generateCts;
    private CancellationTokenSource? _enhanceCts;
    private List<string> _availableModels = [];
    private string?      _selectedModelFile;
    private Avalonia.Media.Imaging.Bitmap? _lastBitmap;
    private DateTime? _stepOneTime;
    private DispatcherTimer? _dotTimer;
    private int _dotCount;
    private DispatcherTimer? _loadingTimer;
    private int _loadDotCount;
    private bool _llmWasUnloadedThisSession; // true once Low VRAM swap occurred this Image Studio session
    private bool _closingHandled;            // guard against double-close in the async reload path
    private bool _pendingDispose;            // dispose _imgGen after active generation finishes

    private record struct OptProfile(string Width, string Height, string Steps, double Cfg, string Sampler, bool Karras = false);
    private static readonly Dictionary<string, OptProfile> _profiles = new()
    {
        ["Speed"]   = new("512",  "512",  "15", 7.0, "Euler a",    Karras: false),
        ["Quality"] = new("768",  "768",  "30", 7.5, "DPM++ 2M",   Karras: true),
        // Sampler choice doesn't change memory use; LCM only suits LCM-distilled models and makes others mushy.
        ["LowVram"] = new("512",  "512",  "20", 7.0, "Euler a",    Karras: false),
    };

    // Parameterless constructor required by Avalonia AXAML compiler
    public ImageGenWindow() : this(new AppSettings()) { }

    // imgGen is owned by MainWindow and shared across open/close cycles: do NOT dispose it here
    public ImageGenWindow(AppSettings settings, ILocalModelBackend? llmBackend = null, ImageGenService? imgGen = null,
        Func<bool>? chatBusy = null, Action? saveSettings = null, Action? reloadSettings = null)
    {
        InitializeComponent();
        _settings   = settings;
        _chatBusy = chatBusy ?? (() => false);
        _saveSettings = saveSettings ?? settings.Save;
        _reloadSettings = reloadSettings ?? settings.ReloadFromDisk;
        _llmBackend = llmBackend;
        _ownsImgGen = imgGen == null;
        _imgGen     = imgGen ?? new ImageGenService();
        _imgGen.ProgressUpdated += OnProgressUpdated;
        _imgGen.StageChanged    += OnEngineStage;
        _imgGen.PreviewReady    += OnEnginePreview;
        InitEditPhoto();
        InferenceStateChanged += ApplyPendingBackend;
        Opened  += OnOpened;
        Closing += OnWindowClosing;
        Closed += (_, _) => { IsClosed = true; };
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingHandled) return; // Second Close() fired by ReloadLlmAndClose: let it through

        _generateCts?.Cancel();
        _enhanceCts?.Cancel();
        StopDotTimer();
        StopLoadAnim();
        _imgGen.ProgressUpdated -= OnProgressUpdated;
        _imgGen.StageChanged    -= OnEngineStage;
        _imgGen.PreviewReady    -= OnEnginePreview;
        // Edit Photo sliders/checkboxes only update settings in memory; persist them now, because
        // the next open reloads settings from disk.
        try { _saveSettings(); } catch { }

        // When the whole app is quitting (main window closing), don't reload the chat model just to
        // throw it away, and don't cancel this close: that would cancel the app's exit too.
        bool appClosing = e.CloseReason is WindowCloseReason.OwnerWindowClosing or WindowCloseReason.ApplicationShutdown
                          || Helpers.ToolWindows.IsClosingWithApp(this);
        _motion?.Close();   // Bring to life belongs to this Lightbox picture; it stops with it
        if (!appClosing && _llmWasUnloadedThisSession && _llmBackend != null
            && !_llmBackend.IsModelLoaded && !string.IsNullOrEmpty(_settings.LastModelPath)
            && !_busy && !_chatBusy() && !_motionBusy && !_enhancing)   // a video still letting go of the card, or an enhance waking it: chat wakes on its own
        {
            // Reload the chat model before closing so the main chat window is ready immediately
            e.Cancel = true;
            _closingHandled = true;
            _ = ReloadLlmAndClose();
        }
        else
        {
            if (_ownsImgGen)
            {
                // If a native SD.NET call is still running we cannot safely dispose mid-generation.
                // Set the flag so the GenerateBtn_Click finally block disposes when it finishes.
                if (_busy) _pendingDispose = true;
                else _imgGen.Dispose();
            }
        }
    }

    private async Task ReloadLlmAndClose()
    {
        _reloadingChat = true;
        InferenceStateChanged?.Invoke();
        SwapPanel.IsVisible          = true;
        SwapProgress.IsIndeterminate = true;
        SwapStatus.Text              = "Putting the chat model back in memory so you can chat again. This may take a moment…";
        try
        {
            await _llmBackend!.LoadModelAsync(_settings.LastModelPath!, CancellationToken.None);
        }
        catch { }
        finally { _reloadingChat = false; InferenceStateChanged?.Invoke(); }
        if (_ownsImgGen) _imgGen.Dispose();
        Close(); // fires OnWindowClosing again; _closingHandled=true so it's a no-op
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        _openedOnce = true;
        _reloadSettings();
        LoadControls();
        RefreshAlbum();
        // Choosing a model or adding one opens another window; close the card first.
        if (PaintingPopup.Child is Control painting)
            painting.AddHandler(Button.ClickEvent, (_, ev) =>
            {
                if (ev.Source is Avalonia.Visual v && (IsWithin(v, ModelPickerBtn) || IsWithin(v, AddModelBtn)))
                    PaintingPopup.IsOpen = false;
            }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        // Back from the online helper after a Get it: pick up the downloaded helper file
        Activated += (_, _) => PickUpDownloadedHelperFiles();
        // The Get it buttons depend on what the main window set after construction
        Opened += (_, _) => UpdateModelRequirements();
        ScanModels();
        // Restore last selected image model
        if (!string.IsNullOrEmpty(_settings.LastImageModelName) &&
            _availableModels.Contains(_settings.LastImageModelName))
        {
            _selectedModelFile = _settings.LastImageModelName;
            UpdateModelBtn();
        }
        ScanAndFillVaeCombo();
        ScanAndFillEncoderCombos();
        ScanAndFillCnModelCombo();
        UpdateModelRequirements();
        RefreshChatAvailability();
        if (ImageGenService.TakeCrashNote() is { } crashNote) ImgStatus.Text = crashNote;
        // A picture the Album asked for before the Lightbox had opened: shown now that the controls are filled in
        if (_pendingAlbumPicture is { } pending) { _pendingAlbumPicture = null; ShowAlbumPicture(pending); }
    }

    private void LoadControls()
    {
        _loading = true;

        _simpleMode                = _settings.ImageStudioSimpleMode;
        SimpleModeSwitch.IsChecked = _simpleMode;
        LowVramSwitch.IsChecked    = _settings.ImageGenLowVram;
        _imgGen.LowVramMode        = _settings.ImageGenLowVram;
        _imgGen.UseEngine          = PictureEngineHost.ShouldUse(_settings);
        if (_imgGen.UseEngine)
            LowVramHint.Text = "Uses less graphics memory and pauses the chat model while painting, leaving room for both. Big models run either way.";
        _imgGen.LoraFolder         = _settings.LoraModelsFolder;
        _imgGen.ActiveLoras        = _settings.ActiveLoras;

        CfgSlider.Value = _settings.ImageCfgScale;
        CfgLabel.Text   = $"{_settings.ImageCfgScale:F1}";
        SeedBox.Text    = _settings.ImageSeed.ToString();
        WidthBox.Text   = _settings.ImageWidth.ToString();
        HeightBox.Text  = _settings.ImageHeight.ToString();
        StepsBox.Text   = _settings.ImageSteps.ToString();

        SamplerCombo.Items.Clear();
        foreach (var s in ImageGenService.SamplerNames)
            SamplerCombo.Items.Add(s);

        var savedSampler = ImageGenService.SamplerNames
            .FirstOrDefault(s => s.Equals(_settings.ImageSampler, StringComparison.OrdinalIgnoreCase))
            ?? ImageGenService.SamplerNames[0];
        SamplerCombo.SelectedItem = savedSampler;

        KarrasCheck.IsChecked = _settings.ImageKarras;

        HiresCheck.IsChecked = _settings.ImageHiresFix;
        HiresOptionsPanel.IsVisible = _settings.ImageHiresFix;

        HiresScaleCombo.Items.Clear();
        foreach (var s in new[] { "1.25×", "1.5×", "2×" })
            HiresScaleCombo.Items.Add(s);
        HiresScaleCombo.SelectedIndex = _settings.ImageHiresScale switch
        {
            <= 1.3f  => 0,
            <= 1.75f => 1,
            _        => 2,
        };

        HiresDenoiseCombo.Items.Clear();
        foreach (var s in new[] { "0.3", "0.4", "0.5", "0.6", "0.7" })
            HiresDenoiseCombo.Items.Add(s);
        var denoiseSaved = $"{_settings.ImageHiresDenoising:F1}";
        HiresDenoiseCombo.SelectedItem = HiresDenoiseCombo.Items.Cast<string?>()
            .FirstOrDefault(x => x == denoiseSaved) ?? "0.5";

        LoadEditControls();
        _loading = false;
        UpdateModeVisibility();
        UpdateLoraHint();
    }

    private void ScanModels()
    {
        var folder = _settings.ImageModelsFolder;
        _availableModels = ImageGenService.ScanModels(folder);
        // If the currently selected model is no longer present, deselect it
        if (_selectedModelFile != null && !_availableModels.Contains(_selectedModelFile))
        {
            _selectedModelFile = null;
        }
        UpdateModelBtn();
        ImgStatus.Text = _availableModels.Count == 0
            ? string.IsNullOrEmpty(folder)
                ? "Set your Image Models Folder in Settings to get started."
                : "No models found yet. Add one with 'Add model' under Painting with."
            : "";
    }

    private void UpdateModelBtn()
    {
        ModelPickerBtn.Content = _selectedModelFile != null
            ? AppHelpers.TruncateName(_selectedModelFile, 40)
            : "Choose a picture model";
        PaintingText.Text = _selectedModelFile != null
            ? AppHelpers.TruncateName(Path.GetFileNameWithoutExtension(_selectedModelFile), 26)
            : "no model yet";
    }

    private async void ModelPickerBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var folder = _settings.ImageModelsFolder;
        var modelInfos = _availableModels.Select(f =>
        {
            var fullPath  = string.IsNullOrEmpty(folder) ? f : Path.Combine(folder, f);
            var sizeBytes = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0L;
            var size      = sizeBytes > 0 ? FormatBytes(sizeBytes) : "";
            // Tag GGUF image models as experimental (only here: GGUF is the normal,
            // fully-supported format for chat models, so the chat picker is untouched).
            // The built-in picture engine runs GGUF picture models fully; only the classic one is shaky.
            var isGguf = f.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !_imgGen.UseEngine;
            var label  = isGguf
                ? (string.IsNullOrEmpty(size) ? "GGUF (experimental here)" : $"{size}  ·  experimental with the classic engine")
                : size;
            return new ModelInfo(f, Path.GetFileNameWithoutExtension(f),
                label, BackendType.LLamaSharp, sizeBytes);
        }).ToList();

        var win = new ModelPickerWindow(
            modelInfos,
            _settings.FavoriteImageModels,
            _selectedModelFile,
            () => _saveSettings(),
            "Choose a picture model",
            showVramHints: true);

        var result = await win.ShowDialog<ModelInfo?>(this);
        if (result == null) return;

        var previousModel            = _selectedModelFile;
        _selectedModelFile           = result.Id;
        _settings.LastImageModelName = result.Id;
        _saveSettings();
        UpdateModelBtn();

        var modelPath = string.IsNullOrEmpty(folder) ? result.Id : Path.Combine(folder, result.Id);
        if (_imgGen.LoadedModelPath != modelPath)
            _imgGen.ForceReloadOnNext();
        ImgStatus.Text = $"Model selected: {result.Id}";
        UpdateModelRequirements();
        // A different model usually needs different settings (size, steps, CFG, sampler) and its own
        // VAE and text encoder.
        if (previousModel != result.Id)
        {
            var matched = AutoPickCompanions(modelPath);
            ApplyRecommendedSettings(announceUnknown: false);
            if (matched is not null) ImgStatus.Text = $"{ImgStatus.Text} {matched}".Trim();
        }
    }

    // ── Mode / visibility ─────────────────────────────────────────────────

    private void UpdateModeVisibility()
    {
        AdvancedToggleBtn.IsVisible = !_simpleMode;
        AdvancedPanel.IsVisible     = !_simpleMode && _advancedOpen;
    }

    private void SimpleModeSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _simpleMode = SimpleModeSwitch.IsChecked == true;
        _settings.ImageStudioSimpleMode = _simpleMode;
        _saveSettings();
        UpdateModeVisibility();
    }

    private void LowVramSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ImageGenLowVram = LowVramSwitch.IsChecked == true;
        _imgGen.LowVramMode       = _settings.ImageGenLowVram;
        _imgGen.ForceReloadOnNext(); // model must reload with new VRAM flags
        _saveSettings();
        ImgStatus.Text = _settings.ImageGenLowVram
            ? "Low VRAM on: the image model is split between your GPU and system RAM (slower, but bigger models fit), and the chat model may pause to make room. Chat reloads when you close this window or send a message."
            : "Low VRAM off.";
    }

    private void ProfileBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!_profiles.TryGetValue(tag, out var profile)) return;

        WidthBox.Text   = profile.Width;
        HeightBox.Text  = profile.Height;
        StepsBox.Text   = profile.Steps;
        CfgSlider.Value = profile.Cfg;
        CfgLabel.Text   = $"{profile.Cfg:F1}";

        var match = SamplerCombo.Items.Cast<string?>()
            .FirstOrDefault(s => s != null && s.Equals(profile.Sampler, StringComparison.OrdinalIgnoreCase));
        if (match != null) SamplerCombo.SelectedItem = match;

        KarrasCheck.IsChecked = profile.Karras;

        var karrasNote = profile.Karras ? " + Karras" : "";
        ImgStatus.Text = $"{tag} settings: {profile.Width}×{profile.Height}, {profile.Steps} steps, {profile.Sampler}{karrasNote}";

        // Edit mode keeps the photo's shape: use the profile's size as the long side instead.
        if (_editMode && int.TryParse(profile.Width, out var pw) && int.TryParse(profile.Height, out var ph))
            ApplyEditLongSide(Math.Max(pw, ph));
    }

    // ── Model combo ───────────────────────────────────────────────────────

    private void RefreshModelsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ScanModels();
        ScanAndFillVaeCombo();
        ScanAndFillEncoderCombos();
        ScanAndFillCnModelCombo();
    }

    // ── Encoder combos (CLIP-L, CLIP-G, T5-XXL) ──────────────────────────

    private void ScanAndFillEncoderCombos()
    {
        _loading = true;

        var folder   = _settings.TextEncodersFolder;
        var encoders = ImageGenService.ScanModels(folder);

        void Fill(ComboBox combo, string lastName)
        {
            combo.Items.Clear();
            combo.Items.Add("None");
            foreach (var f in encoders) combo.Items.Add(f);
            if (!string.IsNullOrEmpty(lastName))
            {
                var match = combo.Items.Cast<string?>()
                    .FirstOrDefault(v => string.Equals(v, lastName, StringComparison.OrdinalIgnoreCase));
                combo.SelectedItem = match ?? combo.Items[0];
            }
            else combo.SelectedIndex = 0;
        }

        Fill(ClipLCombo, _settings.LastClipLName);
        Fill(ClipGCombo, _settings.LastClipGName);
        Fill(T5Combo,    _settings.LastT5xxlName);
        Fill(LlmCombo,   _settings.LastLlmEncoderName);

        string EncoderPath(string name) =>
            string.IsNullOrEmpty(name) || string.IsNullOrEmpty(folder)
                ? "" : Path.Combine(folder, name);

        _imgGen.ClipLPath = EncoderPath(_settings.LastClipLName);
        _imgGen.ClipGPath = EncoderPath(_settings.LastClipGName);
        _imgGen.T5xxlPath = EncoderPath(_settings.LastT5xxlName);
        _imgGen.LlmPath   = EncoderPath(_settings.LastLlmEncoderName);

        _loading = false;
    }

    private void LlmCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var sel    = LlmCombo.SelectedItem as string ?? "None";
        var folder = _settings.TextEncodersFolder;
        _settings.LastLlmEncoderName = sel == "None" ? "" : sel;
        _imgGen.LlmPath              = sel == "None" || string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, sel);
        _saveSettings();
        UpdateModelRequirements();
    }

    // "What it needs" (UpdateModelRequirements) lives in ImageGenWindow.Recipes.cs with the helper-file matching.

    private void ClipLCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var sel    = ClipLCombo.SelectedItem as string ?? "None";
        var folder = _settings.TextEncodersFolder;
        _settings.LastClipLName = sel == "None" ? "" : sel;
        _imgGen.ClipLPath       = sel == "None" || string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, sel);
        _saveSettings();
        UpdateModelRequirements();
    }

    private void ClipGCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var sel    = ClipGCombo.SelectedItem as string ?? "None";
        var folder = _settings.TextEncodersFolder;
        _settings.LastClipGName = sel == "None" ? "" : sel;
        _imgGen.ClipGPath       = sel == "None" || string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, sel);
        _saveSettings();
        UpdateModelRequirements();
    }

    private void T5Combo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var sel    = T5Combo.SelectedItem as string ?? "None";
        var folder = _settings.TextEncodersFolder;
        _settings.LastT5xxlName = sel == "None" ? "" : sel;
        _imgGen.T5xxlPath       = sel == "None" || string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, sel);
        _saveSettings();
        UpdateModelRequirements();
    }

    // ── ControlNet ────────────────────────────────────────────────────────

    private void ScanAndFillCnModelCombo()
    {
        _loading = true;

        var folder = _settings.ControlNetModelsFolder;
        var models = ImageGenService.ScanModels(folder); // same scan logic: .safetensors + .ckpt

        CnModelCombo.Items.Clear();
        CnModelCombo.Items.Add("None (disabled)");
        foreach (var m in models)
            CnModelCombo.Items.Add(m);

        var last = _settings.LastControlNetModelName;
        if (!string.IsNullOrEmpty(last))
        {
            var match = CnModelCombo.Items.Cast<string?>()
                .FirstOrDefault(v => string.Equals(v, last, StringComparison.OrdinalIgnoreCase));
            CnModelCombo.SelectedItem = match ?? CnModelCombo.Items[0];
        }
        else
        {
            CnModelCombo.SelectedIndex = 0;
        }

        // Sync service ControlNetModelPath with restored selection
        _imgGen.ControlNetModelPath = (!string.IsNullOrEmpty(last) && !string.IsNullOrEmpty(folder))
            ? Path.Combine(folder, last)
            : "";

        _loading = false;
    }

    private void CnModelCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var selected = CnModelCombo.SelectedItem as string ?? "None (disabled)";
        var folder   = _settings.ControlNetModelsFolder;

        if (selected == "None (disabled)" || string.IsNullOrEmpty(folder))
        {
            _settings.LastControlNetModelName = "";
            _imgGen.ControlNetModelPath       = "";
        }
        else
        {
            _settings.LastControlNetModelName = selected;
            _imgGen.ControlNetModelPath       = Path.Combine(folder, selected);
        }
        _saveSettings();
        // Changing ControlNetModelPath changes the cache key → next Generate reloads with CN model
    }

    private void RefreshCnModelsBtn_Click(object? sender, RoutedEventArgs e)
        => ScanAndFillCnModelCombo();

    private async void PickCnImageBtn_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Select a control image",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] },
                new FilePickerFileType("All files") { Patterns = ["*.*"] }
            ]
        });

        if (files.Count == 0) return;

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        _cnImagePath = path;
        _imgGen.ControlNetImagePath = path;
        CnImageLabel.Text      = Path.GetFileName(path);
        ClearCnImageBtn.IsVisible = true;
        ImgStatus.Text = $"CN control image: {Path.GetFileName(path)}";
    }

    private void ClearCnImageBtn_Click(object? sender, RoutedEventArgs e)
    {
        _cnImagePath                = null;
        _imgGen.ControlNetImagePath = "";
        CnImageLabel.Text           = "No control image selected";
        ClearCnImageBtn.IsVisible   = false;
    }

    // ── VAE combo ─────────────────────────────────────────────────────────

    private void ScanAndFillVaeCombo()
    {
        _loading = true;

        var folder = _settings.VaeModelsFolder;
        var vaes   = ImageGenService.ScanModels(folder); // same scan logic: .safetensors + .ckpt

        VaeCombo.Items.Clear();
        VaeCombo.Items.Add("None (built-in)");
        foreach (var v in vaes)
            VaeCombo.Items.Add(v);

        var lastVae = _settings.LastVaeName;
        if (!string.IsNullOrEmpty(lastVae))
        {
            var match = VaeCombo.Items.Cast<string?>()
                .FirstOrDefault(v => string.Equals(v, lastVae, StringComparison.OrdinalIgnoreCase));
            VaeCombo.SelectedItem = match ?? VaeCombo.Items[0];
        }
        else
        {
            VaeCombo.SelectedIndex = 0;
        }

        // Sync service VaePath with the restored selection
        _imgGen.VaePath = (!string.IsNullOrEmpty(lastVae) && !string.IsNullOrEmpty(folder))
            ? Path.Combine(folder, lastVae)
            : "";

        _loading = false;
    }

    private void VaeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var selected = VaeCombo.SelectedItem as string ?? "None (built-in)";
        var folder   = _settings.VaeModelsFolder;

        if (selected == "None (built-in)" || string.IsNullOrEmpty(folder))
        {
            _settings.LastVaeName = "";
            _imgGen.VaePath       = "";
        }
        else
        {
            _settings.LastVaeName = selected;
            _imgGen.VaePath       = Path.Combine(folder, selected);
        }
        _saveSettings();
        // Changing VaePath changes the _loadedVaePath cache key in ImageGenService,
        // so the next Generate will automatically reload the model with the new VAE.
        UpdateModelRequirements();
    }

    // ── Prompt history ────────────────────────────────────────────────────

    private async void HistoryBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings.PromptHistory.Count == 0)
        {
            ImgStatus.Text = "No prompt history yet. Make a picture first.";
            return;
        }
        var win    = new PromptHistoryWindow(_settings);
        var result = await win.ShowDialog<PromptHistoryEntry?>(this);
        if (result != null)
        {
            PromptBox.Text    = result.Prompt;
            NegPromptBox.Text = result.NegativePrompt;
        }
    }

    private void SavePromptToHistory(string prompt, string neg)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return;
        var h = _settings.PromptHistory;
        h.RemoveAll(p => string.Equals(p.Prompt, prompt, StringComparison.Ordinal));
        h.Insert(0, new PromptHistoryEntry { Prompt = prompt, NegativePrompt = neg });
        if (h.Count > 20) h.RemoveRange(20, h.Count - 20);
    }

    // ── Prompt Library ────────────────────────────────────────────────────

    private void SaveToLibraryBtn_Click(object? sender, RoutedEventArgs e)
    {
        var prompt = PromptBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(prompt))
        {
            ImgStatus.Text = "Type a prompt first, then Save to Library.";
            return;
        }
        LibNameBox.Text        = prompt.Length > 50 ? prompt[..50] : prompt;
        SaveLibPanel.IsVisible = true;
        LibNameBox.Focus();
        LibNameBox.SelectAll();
    }

    private void ConfirmSaveLibBtn_Click(object? sender, RoutedEventArgs e)
    {
        var name   = LibNameBox.Text?.Trim() ?? "";
        var prompt = PromptBox.Text?.Trim() ?? "";
        var neg    = NegPromptBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(prompt)) return;

        _settings.PromptLibrary.Add(new PromptLibraryEntry { Name = name, Prompt = prompt, NegativePrompt = neg });
        _saveSettings();
        SaveLibPanel.IsVisible = false;
        ImgStatus.Text = $"Saved \"{name}\" to Prompt Library.";
    }

    private void CancelSaveLibBtn_Click(object? sender, RoutedEventArgs e)
        => SaveLibPanel.IsVisible = false;

    private async void PromptLibraryBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings.PromptLibrary.Count == 0)
        {
            ImgStatus.Text = "Prompt Library is empty. Use keep prompt under the prompt to add one.";
            return;
        }
        var win    = new PromptLibraryWindow(_settings);
        var result = await win.ShowDialog<PromptLibraryEntry?>(this);
        if (result != null)
        {
            PromptBox.Text    = result.Prompt;
            NegPromptBox.Text = result.NegativePrompt;
            ImgStatus.Text    = $"Loaded: {result.Name}";
        }
    }

    // ── LoRA picker ───────────────────────────────────────────────────────

    private async void LoraPickerBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win    = new LoraPickerWindow(_settings);
        var result = await win.ShowDialog<List<LoraSelection>?>(this);
        if (result == null) return; // cancelled

        _settings.ActiveLoras = result;
        _saveSettings();
        _imgGen.LoraFolder  = _settings.LoraModelsFolder;
        _imgGen.ActiveLoras = result;
        UpdateLoraHint();
    }

    private void UpdateLoraHint()
    {
        var active = _settings.ActiveLoras;
        if (active.Count == 0)
        {
            ActiveLorasHint.IsVisible = false;
            LoraPickerBtn.Content     = "styles";
            return;
        }
        var names = string.Join(", ", active.Select(l =>
            $"{Path.GetFileNameWithoutExtension(l.FileName)} ({l.Multiplier:F1})"));
        ActiveLorasHint.Text      = $"Styles: {names}";
        ActiveLorasHint.IsVisible = true;
        LoraPickerBtn.Content     = $"styles ({active.Count})";
    }

    // ── Aspect ratio presets ─────────────────────────────────────────────

    private void AspectBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var parts = tag.Split(',');
        if (parts.Length != 2) return;
        WidthBox.Text  = parts[0];
        HeightBox.Text = parts[1];
    }

    // ── Negative prompt presets ───────────────────────────────────────────

    private void NegPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var preset  = btn.Tag as string ?? "";
        var current = NegPromptBox.Text?.Trim() ?? "";
        NegPromptBox.Text = string.IsNullOrEmpty(current) ? preset : current + ", " + preset;
    }

    // ── Advanced panel ────────────────────────────────────────────────────

    private void AdvancedToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        _advancedOpen = !_advancedOpen;
        AdvancedToggleBtn.Classes.Set("on", _advancedOpen);
        AdvancedText.Text = _advancedOpen ? "Close" : "Advanced";
        UpdateModeVisibility();
    }

    private void CfgSlider_ValueChanged(object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (CfgLabel is null) return;
        CfgLabel.Text = $"{CfgSlider.Value:F1}";
    }

    private void KarrasCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ImageKarras = KarrasCheck.IsChecked == true;
        _saveSettings();
    }

    private void HiresCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = HiresCheck.IsChecked == true;
        HiresOptionsPanel.IsVisible   = on;
        _settings.ImageHiresFix       = on;
        _saveSettings();
    }

    private void HiresScaleCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.ImageHiresScale = HiresScaleCombo.SelectedIndex switch { 0 => 1.25f, 2 => 2.0f, _ => 1.5f };
        _saveSettings();
    }

    private void HiresDenoiseCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (float.TryParse(HiresDenoiseCombo.SelectedItem as string,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var val))
        {
            _settings.ImageHiresDenoising = val;
            _saveSettings();
        }
    }

    private void ResetDefaultsBtn_Click(object? sender, RoutedEventArgs e)
    {
        CfgSlider.Value = 7.0;
        SeedBox.Text    = "-1";
        WidthBox.Text   = "512";
        HeightBox.Text  = "512";
        StepsBox.Text   = "20";

        var defaultSampler = ImageGenService.SamplerNames[0];
        SamplerCombo.SelectedItem = defaultSampler;

        _loading = true;
        KarrasCheck.IsChecked       = false;
        HiresCheck.IsChecked        = false;
        HiresOptionsPanel.IsVisible = false;
        _loading = false;

        ImgStatus.Text = "Settings reset to defaults.";
    }

    // ── Add model flow ────────────────────────────────────────────────────

    private void AddModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = _settings.ImageModelsFolder;
        AddModelStatus.Text = !string.IsNullOrEmpty(folder)
            ? $"Pick a .safetensors or .ckpt file. It will be copied to:\n{folder}"
            : "Set an Image Models Folder in Settings first, then add a model here.";
        AddModelPanel.IsVisible = true;
    }

    private async void BrowseModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select a model file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Model files") { Patterns = ["*.safetensors", "*.ckpt"] },
                new FilePickerFileType("All files")   { Patterns = ["*.*"] }
            ]
        });

        if (files.Count == 0) return;

        var sourcePath = files[0].TryGetLocalPath();
        if (sourcePath == null) return;

        var folder = _settings.ImageModelsFolder;
        if (string.IsNullOrEmpty(folder))
        {
            AddModelStatus.Text = "Set an Image Models Folder in Settings first.";
            return;
        }

        var fileName = Path.GetFileName(sourcePath);
        var destPath = Path.Combine(folder, fileName);

        if (string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase))
        {
            AddModelStatus.Text = "That file is already in the models folder.";
            ScanModels();
            return;
        }

        if (File.Exists(destPath))
        {
            AddModelStatus.Text = "A file with that name is already in the models folder.";
            ScanModels();
            return;
        }

        AddModelStatus.Text = $"Copying {fileName}. Large files can take a minute…";
        try
        {
            Directory.CreateDirectory(folder);
            // Copied under a temporary name first: a full disk or a removed drive leaves no half model in the list
            var partial = destPath + ".copying";
            try { await Task.Run(() => { File.Copy(sourcePath, partial, overwrite: true); File.Move(partial, destPath); }); }
            catch { try { File.Delete(partial); } catch { } throw; }
            AddModelStatus.Text = "Done. Refreshing the model list…";
            ScanModels();

            var stem  = Path.GetFileNameWithoutExtension(fileName);
            var match = _availableModels.FirstOrDefault(m => m.Contains(stem, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                _selectedModelFile           = match;
                _settings.LastImageModelName = match;
                _saveSettings();
                UpdateModelBtn();
            }
        }
        catch (Exception ex)
        {
            AddModelStatus.Text = $"Copy failed: {ex.Message}";
        }
    }

    private void CloseAddModelBtn_Click(object? sender, RoutedEventArgs e)
        => AddModelPanel.IsVisible = false;

    private void OpenGenerationsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (OpenAlbumRequested is { } album) { album(); return; }
        var folder = GenerationsFolderPath;
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { ImgStatus.Text = $"Couldn't open the album folder ({folder}): {ex.Message}"; }
    }

    // ── Progress + time remaining ─────────────────────────────────────────

    /// <summary>The picture engine's plain-English stage ("Loading the model…", "Developing the picture…").</summary>
    private void OnEngineStage(string line) => Dispatcher.UIThread.Post(() =>
    {
        if (_busy && !line.StartsWith("Painting", StringComparison.Ordinal)) ImgStatus.Text = line;
    });

    /// <summary>Live preview from the picture engine: the picture emerges while it paints (Create only).</summary>
    private void OnEnginePreview(byte[] png) => Dispatcher.UIThread.Post(() =>
    {
        if (!_busy || _editMode) return;
        try
        {
            var old = ResultImage.Source as Avalonia.Media.Imaging.Bitmap;
            ResultImage.Source = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(png));
            ResultImage.IsVisible = true;
            ImagePlaceholder.IsVisible = false;
            if (old is not null && !ReferenceEquals(old, _createBitmap) && !ReferenceEquals(old, _editBitmap)
                && !ReferenceEquals(old, _lastBitmap)) old.Dispose();
        }
        catch { }
    });

    private void OnProgressUpdated(int step, int totalSteps)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (totalSteps <= 0) return;
            GenProgressBar.Value = step * 100.0 / totalSteps;
            ImgStatus.Text = $"Generating… step {step}/{totalSteps}" + (_imgGen.WeightsOffloaded ? "  (model split between GPU and system RAM, so this is slower)" : "");

            var now = DateTime.Now;
            _stepOneTime ??= now;

            if (step >= totalSteps)
            {
                // All diffusion steps done: VAE decode still running (can take several seconds)
                StopDotTimer();
                StartDotTimer();
            }
            else if (step > 0)
            {
                var elapsed      = (now - _stepOneTime.Value).TotalSeconds;
                var secsPerStep  = elapsed / step;
                var remaining    = secsPerStep * (totalSteps - step);

                StopDotTimer();
                TimeRemainingLabel.IsVisible = true;

                if (remaining < 2)
                {
                    StartDotTimer();
                }
                else
                {
                    var ts = TimeSpan.FromSeconds(remaining);
                    TimeRemainingLabel.Text = ts.TotalMinutes >= 1
                        ? $"{(int)ts.TotalMinutes}:{ts.Seconds:D2} remaining"
                        : $"{(int)remaining} s remaining";
                }
            }
        });
    }

    private void StartDotTimer()
    {
        if (_dotTimer != null) return;
        _dotCount = 1;
        TimeRemainingLabel.IsVisible = true;
        TimeRemainingLabel.Text      = "Any second now.";
        _dotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _dotTimer.Tick += (_, _) =>
        {
            _dotCount = _dotCount % 3 + 1;
            TimeRemainingLabel.Text = "Any second now" + new string('.', _dotCount);
        };
        _dotTimer.Start();
    }

    private void StopDotTimer()
    {
        _dotTimer?.Stop();
        _dotTimer = null;
    }

    // ── Model-loading button animation ────────────────────────────────────

    private void StartLoadAnim()
    {
        if (_loadingTimer != null) return;
        _loadDotCount = 1;
        UpdateLoadBtn();
        _loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _loadingTimer.Tick += (_, _) => { _loadDotCount = _loadDotCount % 3 + 1; UpdateLoadBtn(); };
        _loadingTimer.Start();
    }

    private void UpdateLoadBtn() =>
        GenerateBtn.Content = "Loading" + new string('.', _loadDotCount);

    private void StopLoadAnim()
    {
        _loadingTimer?.Stop();
        _loadingTimer = null;
        GenerateBtn.Content = "Stop";
    }

    // ── Prompt enhancer ───────────────────────────────────────────────────

    private async void EnhanceBtn_Click(object? sender, RoutedEventArgs e)
    {
        // A slow computer can take minutes to write one, so while it writes, the button stops it
        if (_enhancing)
        {
            _enhanceCts?.Cancel();
            return;
        }
        if (_chatBusy() || IsUsingInference)
        {
            ImgStatus.Text = "Finish the current model operation before enhancing a prompt. You can still browse the options.";
            return;
        }
        if (EnhanceRequested is not { } enhance)
        {
            ImgStatus.Text = "Enhance works when the Lightbox is opened from TalkBuddy's chat window.";
            return;
        }

        var current = PromptBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(current))
        {
            ImgStatus.Text = "Type a prompt first, then enhance.";
            return;
        }
        var modelPath = SelectedImageModelPath();
        var arch = modelPath is not null && File.Exists(modelPath) ? _imgGen.InspectModel(modelPath) : ModelArchInfo.Unknown;

        _enhanceCts?.Cancel();
        _enhanceCts = new CancellationTokenSource();
        var ct = _enhanceCts.Token;
        _enhancing = true;
        InferenceStateChanged?.Invoke();
        RefreshChatAvailability();
        EnhanceBtn.Content   = "stop enhancing";
        ImgStatus.Text       = "Writing a detailed description…";
        LastSeedLabel.IsVisible = false;
        void Stage(string line) => Dispatcher.UIThread.Post(() => { if (_enhancing) ImgStatus.Text = line; });

        try
        {
            var (text, writer, note) = await enhance(current, arch, Stage, ct);
            if (text is null)
                ImgStatus.Text = $"Couldn't enhance the prompt: {note ?? "nothing came back"}. Your own words are still in the box.";
            else if ((PromptBox.Text?.Trim() ?? "") != current)
                ImgStatus.Text = "You changed the prompt while it was being rewritten, so your version was kept.";
            else
            {
                PromptBox.Text = text;
                ImgStatus.Text = EnhancedStatus(writer, text, MainWindow.PictureWordLimit(arch));
            }
        }
        catch (OperationCanceledException) { ImgStatus.Text = "Enhancement stopped. Your own words are still in the box."; }
        catch (Exception ex)               { ImgStatus.Text = $"Enhance error: {ex.Message}"; }
        finally
        {
            EnhanceBtn.IsEnabled = true;
            EnhanceBtn.Content   = "enhance";
            _enhanceCts?.Dispose();
            _enhanceCts = null;
            _enhancing = false;
            RefreshChatAvailability();
            InferenceStateChanged?.Invoke();
        }
    }

    /// <summary>The line after enhance: who wrote it, how long it is and, for older models, why it's short.</summary>
    private string EnhancedStatus(string? writer, string text, int limit)
    {
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var who = writer is null ? "Your prompt was expanded into a detailed description" : $"{writer} rewrote your prompt";
        var size = limit == MainWindow.ShortPictureWords
            ? $" ({words} words: this model reads only about {limit}, so the most important things come first)"
            : $" ({words} words)";
        return $"{who}{size}. Change anything you like, then {GenerateIdleLabel}.";
    }

    // Lock/unlock controls that must not change while a model is loading or generating
    private void SetControlsLocked(bool locked)
    {
        ModelPickerBtn.IsEnabled   = !locked;
        VaeCombo.IsEnabled         = !locked;
        ClipLCombo.IsEnabled       = !locked;
        ClipGCombo.IsEnabled       = !locked;
        T5Combo.IsEnabled          = !locked;
        CnModelCombo.IsEnabled     = !locked;
        LowVramSwitch.IsEnabled    = !locked;
        RefreshModelsBtn.IsEnabled = !locked;
        SetEditControlsLocked(locked);
        RefreshChatAvailability();
    }

    public void RefreshChatAvailability()
    {
        bool chatBusy = _chatBusy();
        bool videoBusy = OtherGpuWork?.Invoke() is not null;
        GenerateBtn.IsEnabled = _busy || (!chatBusy && !_enhancing && !_reloadingChat && !_motionBusy && !videoBusy);
        EnhanceBtn.IsEnabled = _enhancing || (!chatBusy && !IsUsingInference && !videoBusy);   // while enhancing it stops
        if (chatBusy && !IsUsingInference)
            ImgStatus.Text = "Chat is replying. You can browse options; generate or enhance after the reply finishes.";
        else if (ImgStatus.Text?.StartsWith("Chat is replying.", StringComparison.Ordinal) == true)
            ImgStatus.Text = "Ready. Browsing options does not unload the chat model.";
    }

    // ── Generate ──────────────────────────────────────────────────────────

    private async void GenerateBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            _generateCts?.Cancel();
            return;
        }

        if (_chatBusy() || _enhancing || _reloadingChat)
        {
            ImgStatus.Text = "Wait for the current reply to finish or stop it before generating. Browsing options is available now.";
            return;
        }
        if (_motionBusy)
        {
            ImgStatus.Text = "Bring to life is making a video with the graphics card. You can paint again when it's done.";
            return;
        }
        if (OtherGpuWork?.Invoke() is { } videoWork) { ImgStatus.Text = videoWork; return; }

        if (_loadingPhoto) { ImgStatus.Text = "Wait a moment for the photo to finish opening."; return; }
        var editing   = _editMode;
        var editPhoto = _editPhotoPath;
        if (editing && (editPhoto is null || !File.Exists(editPhoto)))
        {
            ImgStatus.Text = "Choose a photo to edit first: press Choose photo, or drag one onto the frame.";
            return;
        }
        // Paint an Area: snapshot the painted mask now (the canvas stays editable after the run).
        byte[]? maskPng = null;
        if (editing && PaintTool)
        {
            maskPng = MaskLayer.ExportMaskPng();
            if (maskPng is null)
            {
                ImgStatus.Text = "Paint over the part of the photo you want to change first (press Show before if you're looking at a result).";
                return;
            }
        }
        var fillMasked = FillMaskedCheck.IsChecked == true;
        // 💬 Describe a Change: the photo is a reference the model edits per the instruction.
        var describing = editing && DescribeTool;
        if (describing && SelectedModelCannotFollowInstructions())
        {
            ImgStatus.Text = "This model can't follow edit instructions (it's a classic SD/SDXL model). Use Restyle or Erase, or pick an edit model like Qwen-Image-Edit or FLUX Kontext.";
            return;
        }

        var prompt = PromptBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(prompt))
        {
            if (editing) ImgStatus.Text = "Describe how the picture should look after the edit, for example \"the same scene at sunset\".";
            return;
        }

        var selectedFile = _selectedModelFile;
        if (string.IsNullOrEmpty(selectedFile))
        {
            ImgStatus.Text = "No model selected. Click 'Select Model ▼' to pick one.";
            return;
        }

        var folder = _settings.ImageModelsFolder;
        if (string.IsNullOrEmpty(folder))
        {
            ImgStatus.Text = "Set an Image Models Folder in Settings first.";
            return;
        }

        var modelPath = Path.Combine(folder, selectedFile);
        if (!File.Exists(modelPath))
        {
            ImgStatus.Text = $"Model file not found: {selectedFile}";
            return;
        }

        Avalonia.Media.Imaging.Bitmap? replacedResult = null;   // freed once the new result is on screen
        _busy = true;
        InferenceStateChanged?.Invoke();
        _generateCts = new CancellationTokenSource();
        SetControlsLocked(true);
        GenerateBtn.Content           = "Stop";
        ImgStatus.Text                = "";
        RefreshImageView();
        SaveBtn.IsVisible             = false;
        GenProgressBar.Value          = 0;
        GenProgressBar.IsVisible      = true;
        TimeRemainingLabel.IsVisible  = false;
        TimeRemainingLabel.Text       = "";
        LastSeedLabel.IsVisible       = false;
        _stepOneTime                  = null;
        StopDotTimer();
        _imgGen.ResetLog();

        try
        {
            // Load balancing: pause the chat model when Low VRAM is on or both models don't fit the card
            // (Settings > Pictures). It comes back when the Lightbox closes.
            var pause = PictureMemory.ShouldPauseChat(_settings, _imgGen.EstimatedNeedBytes(modelPath),
                _settings.LastModelPath, _llmBackend?.IsModelLoaded == true);
            if (pause.Pause && _llmBackend?.IsModelLoaded == true)
            {
                SwapPanel.IsVisible          = true;
                SwapProgress.IsIndeterminate = true;
                SwapStatus.Text              = $"Pausing the chat model: {pause.Reason}…";
                await Task.Run(() => _llmBackend.UnloadModel());
                _llmWasUnloadedThisSession = true;
            }

            // Load image model if needed: first Generate, model switch, or a changed VAE/encoder/ControlNet.
            if (_imgGen.NeedsLoad(modelPath))
            {
                // Tell the fit test how much VRAM the chat model is still holding (it stays resident
                // unless Low VRAM paused it), so a model that only fits an empty GPU gets offloaded.
                _imgGen.OtherGpuUsageBytes = _llmBackend?.IsModelLoaded == true && File.Exists(_settings.LastModelPath)
                    ? new FileInfo(_settings.LastModelPath!).Length : 0;
                ImgStatus.Text = $"Loading model: {selectedFile}…";
                if (SwapPanel.IsVisible) SwapStatus.Text = "Loading image model…";
                StartLoadAnim();
                await _imgGen.LoadModelAsync(modelPath, _generateCts.Token);
                _generateCts.Token.ThrowIfCancellationRequested();   // a load stopped part-way returns quietly
                StopLoadAnim();
            }

            if (SwapPanel.IsVisible) SwapStatus.Text = "Generating image…";

            var width   = Math.Clamp(int.TryParse(WidthBox.Text,  out var w)  ? w  : 512, 64, 4096) / 8 * 8;
            var height  = Math.Clamp(int.TryParse(HeightBox.Text, out var h)   ? h  : 512, 64, 4096) / 8 * 8;
            var steps   = Math.Clamp(int.TryParse(StepsBox.Text,  out var st)  ? st : 20, 1, 150);
            var seed    = int.TryParse(SeedBox.Text,   out var sd)  ? sd : -1;
            var sampler = SamplerCombo.SelectedItem as string ?? ImageGenService.SamplerNames[0];

            var useKarras      = KarrasCheck.IsChecked == true;
            var useHires       = HiresCheck.IsChecked == true;
            var hiresScale     = HiresScaleCombo.SelectedIndex switch { 0 => 1.25f, 2 => 2.0f, _ => 1.5f };
            var hiresDenoise   = float.TryParse(HiresDenoiseCombo.SelectedItem as string,
                                     System.Globalization.NumberStyles.Float,
                                     System.Globalization.CultureInfo.InvariantCulture,
                                     out var hd) ? hd : 0.5f;

            // Edit sizes follow the photo; don't overwrite the Create-mode size with them.
            // (Edit strengths are kept per tool by EditStrengthSlider_ValueChanged.)
            if (!editing)
            {
                _settings.ImageWidth       = width;
                _settings.ImageHeight      = height;
            }
            _settings.ImageSteps           = steps;
            _settings.ImageSeed            = seed;
            _settings.ImageCfgScale        = CfgSlider.Value;
            _settings.ImageSampler         = sampler;
            _settings.ImageKarras          = useKarras;
            _settings.ImageHiresFix        = useHires;
            _settings.ImageHiresScale      = hiresScale;
            _settings.ImageHiresDenoising  = hiresDenoise;
            _settings.LastImageModelName   = selectedFile;
            SavePromptToHistory(prompt, NegPromptBox.Text?.Trim() ?? "");
            _saveSettings();

            var p = new ImageGenParams(
                Prompt:         prompt,
                NegativePrompt: NegPromptBox.Text?.Trim() ?? "",
                Width:          width,
                Height:         height,
                Steps:          steps,
                CfgScale:       CfgSlider.Value,
                SamplerName:    sampler,
                Seed:           seed,
                UseKarras:      useKarras,
                HiresFix:       useHires && !editing,   // hires fix is a text-to-image second pass
                HiresScale:     hiresScale,
                HiresDenoising: hiresDenoise,
                InitImagePath:  editing ? editPhoto : null,
                Strength:       (float)EditStrengthSlider.Value,
                MaskPng:        maskPng,
                FillMasked:     fillMasked,
                UseAsReference: describing
            );

            var bmp = await _imgGen.GenerateAsync(p, _generateCts.Token);
            _lastBitmap = bmp;
            replacedResult = editing ? _editBitmap : _createBitmap;
            if (editing) { _editBitmap = bmp; _editSavedPath = null; _showingBefore = false; }
            else         { _createBitmap = bmp; _createSavedPath = null; }
            SaveBtn.IsVisible = true;   // the picture area itself is refreshed in finally, once _busy clears

            // Auto-save to Generations folder
            var genFolder = GenerationsFolderPath;
            var autoSaved = false;
            try
            {
                Directory.CreateDirectory(genFolder);
                var stamp    = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var raw      = prompt.Length > 30 ? prompt[..30] : prompt;
                var safe     = new string(raw.Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '_').ToArray())
                                   .Trim().Replace(' ', '_');
                var prefix   = editing ? "talkbuddy_edit" : "talkbuddy";
                var autoPath = Path.Combine(genFolder, $"{prefix}_{stamp}_{safe}.png");
                for (int n = 2; File.Exists(autoPath); n++) autoPath = Path.Combine(genFolder, $"{prefix}_{stamp}_{safe}_{n}.png");
                await Task.Run(() => { using var fs = File.Create(autoPath); bmp.Save(fs, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); });
                autoSaved = true;
                if (editing) _editSavedPath = autoPath; else _createSavedPath = autoPath;
                WriteRecipe(autoPath, new PictureRecipe(prompt, p.NegativePrompt, selectedFile ?? "", seed, width, height,
                    steps, (float)CfgSlider.Value, sampler, editing ? _editTool : "Create",
                    editing && !describing ? (float)EditStrengthSlider.Value : null, DateTime.Now));
                RefreshAlbum();
            }
            catch { }

            if (_imgGen.LastImageLooksBlank)
            {
                ImgStatus.Text = "The image came out blank or solid. Usually a VAE mismatch or fp8 precision issue. Try the VAE this model recommends, or a non-fp8 build.";
                LastSeedLabel.IsVisible = false;
            }
            else
            {
                ImgStatus.Text = autoSaved ? "Done! Auto-saved to Generations folder." : "Done!";
                LastSeedLabel.Text      = seed == -1
                    ? "Seed: random  (set a specific seed in Advanced Settings to reproduce this exact image)"
                    : $"Seed: {seed}  (copy this into Advanced Settings to reproduce this image)";
                LastSeedLabel.IsVisible = true;
            }
        }
        catch (OperationCanceledException)
        {
            ImgStatus.Text = "Stopped.";
        }
        catch (Exception ex)
        {
            // Prefer a plain-English diagnosis from the native sd.cpp log, then the raw
            // native error, then the managed message, so the user sees the real cause
            // (wrong VAE type, missing Qwen3 encoder, unsupported gguf) not a generic crash.
            var diag   = _imgGen.DiagnoseLastFailure();
            var native = _imgGen.LastNativeError;
            var detail = diag ?? (!string.IsNullOrEmpty(native) ? native : ex.Message);
            ImgStatus.Text = $"{detail} (full log: %AppData%\\TalkBuddy\\imagegen.log)";
        }
        finally
        {
            // Lazy reload: keep the LLM unloaded until Image Studio closes (or user chats).
            // MainWindow.SendMessage will reload on demand if needed.
            if (_llmWasUnloadedThisSession)
            {
                SwapStatus.Text          = "Chat model resting. It comes back when the Lightbox closes.";
                SwapProgress.IsIndeterminate = false; // stop spinner: operation complete (success or fail)
                SwapProgress.Value           = 0;
            }

            StopDotTimer();
            StopLoadAnim();
            TimeRemainingLabel.IsVisible = false;
            SetControlsLocked(false);
            _busy = false;
            RefreshChatAvailability();
            InferenceStateChanged?.Invoke();
            _generateCts?.Dispose();
            _generateCts             = null;
            GenerateBtn.Content      = GenerateIdleLabel;
            GenProgressBar.IsVisible = false;
            RefreshImageView();
            ReleaseUnused(replacedResult);
            if (_pendingDispose && _ownsImgGen) { _pendingDispose = false; _imgGen.Dispose(); }
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1_000_000_000.0:F1} GB",
        >= 1_000_000     => $"{bytes / 1_000_000.0:F0} MB",
        _                => $"{bytes / 1_000.0:F0} KB"
    };

    // ── Save image ────────────────────────────────────────────────────────

    private async void SaveBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastBitmap == null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Image",
            SuggestedFileName = $"talkbuddy_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG Image") { Patterns = ["*.png"] },
                new FilePickerFileType("All files")  { Patterns = ["*.*"] }
            ]
        });

        if (file == null) return;

        try
        {
            await using var stream = await file.OpenWriteAsync();
            _lastBitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            ImgStatus.Text = "Image saved!";
        }
        catch (Exception ex)
        {
            ImgStatus.Text = $"Save failed: {ex.Message}";
        }
    }
}

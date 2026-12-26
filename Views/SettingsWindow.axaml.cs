using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool _loading = true;   // suppress change events during initial load

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _openedWith = settings.Snapshot();
        _origTheme = settings.ThemeName;
        _origFont  = settings.ChatFontSize;
        LoadValues();
        _loading = false;
    }

    // ── Load settings into controls ───────────────────────────────────────

    private void LoadValues()
    {
        // Local models
        ModelsFolderBox.Text     = _settings.ModelsFolder;
        _extraFolders.Clear();
        _extraFolders.AddRange(_settings.ExtraModelsFolders ?? []);
        RenderExtraFolders();
        GpuLayersSlider.Value    = _settings.GpuLayers;   // (the sliders can't show every value: see _slidersAtStart)
        GpuLayersLabel.Text      = $"{_settings.GpuLayers} layers";
        ContextSlider.Value      = _settings.ContextSize;
        ContextLabel.Text        = $"{_settings.ContextSize}";
        ContextAutoChk.IsChecked = _settings.ContextAuto;
        ShowContextMode();
        RepeatSlider.Value       = Math.Round(_settings.RepeatPenalty / 0.05) * 0.05;
        RepeatLabel.Text         = $"{_settings.RepeatPenalty:F2}";
        _slidersAtStart = (GpuLayersSlider.Value, ContextSlider.Value, RepeatSlider.Value);

        GentleAnimChk.IsChecked = _settings.GentleAnimations;
        LoadVoiceValues();
        ClassicPictureChk.IsChecked = _settings.ClassicPictureEngine;
        SoulPaintsChk.IsChecked = _settings.SoulCanPaint;
        PictureEnhanceCombo.SelectedIndex = Math.Max(0, Array.IndexOf(_enhanceModes, _settings.PictureEnhancement));
        PauseChatCombo.SelectedIndex = Math.Max(0, Array.IndexOf(_pauseModes, _settings.PauseChatWhilePainting));
        PictureEnhanceCombo_SelectionChanged(null, null!);
        PauseChatCombo_SelectionChanged(null, null!);
        if (PictureEngineHost.FindServer() is not { } pictureEngine)
            PictureEngineDesc.Text = "The built-in picture engine isn't installed, so pictures are painted inside TalkBuddy. The online helper can install it (Picture engine).";
        else
            _ = Task.Run(() => EngineHelp.PictureEngineTakesKey(pictureEngine)).ContinueWith(t =>
            {
                if (t.Result) return;   // a key for each session: nothing to say
                PictureEngineDesc.Text += $" Your picture engine ({EngineChoice.BuildName(pictureEngine)}) is an older build "
                    + "that runs without a key, so other programs on this computer could use it while it paints. "
                    + "\"Check for newer\" on the online helper's Picture engine card installs one that only TalkBuddy can use.";
            }, TaskScheduler.FromCurrentSynchronizationContext());
        AutoGpuChk.IsChecked  = _settings.GpuModeAuto;
        AutoGpuStatus.Text    = BuildAutoGpuStatus();
        AutoGpuStatus.IsVisible = _settings.GpuModeAuto;

        RadioCpu.IsChecked    = _settings.GpuMode == "CPU";
        RadioHybrid.IsChecked = _settings.GpuMode == "Hybrid";
        RadioGpu.IsChecked    = _settings.GpuMode == "GPU" || (!RadioCpu.IsChecked.GetValueOrDefault() && !RadioHybrid.IsChecked.GetValueOrDefault());

        // External server
        var extType = _settings.BackendType;
        RadioEngine.IsChecked     = extType == BackendType.BuiltIn;
        RadioExtNone.IsChecked    = extType == BackendType.LLamaSharp;  // LLamaSharp = no external server
        var engineExe = Services.EngineHost.FindServer();
        EngineStatusText.Text = engineExe is null
            ? "Not installed yet. The online helper can install it."
            : $"Installed: {EngineChoice.BuildName(engineExe)}";
        RadioExtOllama.IsChecked  = extType == BackendType.Ollama;
        RadioExtLlamaCpp.IsChecked = extType == BackendType.LlamaCpp;

        _ollamaUrl   = _settings.OllamaUrl;
        _llamaCppUrl = _settings.LlamaCppUrl;
        _urlOwner    = extType == BackendType.Ollama   ? BackendType.Ollama
                     : extType == BackendType.LlamaCpp ? BackendType.LlamaCpp
                     : null;
        ExtUrlBox.Text   = extType == BackendType.Ollama ? _ollamaUrl : _llamaCppUrl;
        ExtModelBox.Text = _settings.OllamaModel;

        // Image gen
        ImageModelsFolderBox.Text    = _settings.ImageModelsFolder;
        LoraFolderBox.Text           = _settings.LoraModelsFolder;
        VaeFolderBox.Text            = _settings.VaeModelsFolder;
        TextEncodersFolderBox.Text   = _settings.TextEncodersFolder;
        ControlNetFolderBox.Text     = _settings.ControlNetModelsFolder;
        GenerationsFolderBox.Text    = _settings.GenerationsFolder;

        ThemeCombo.SelectedIndex = Array.IndexOf(_themeNames, _settings.ThemeName);
        if (ThemeCombo.SelectedIndex < 0) ThemeCombo.SelectedIndex = 0;

        RadioFontSmall.IsChecked  = _settings.ChatFontSize <= 12;
        RadioFontMedium.IsChecked = _settings.ChatFontSize == 14;
        RadioFontLarge.IsChecked  = _settings.ChatFontSize >= 18;
        if (!RadioFontSmall.IsChecked.GetValueOrDefault() && !RadioFontLarge.IsChecked.GetValueOrDefault())
            RadioFontMedium.IsChecked = true;

        ShowWelcomeChk.IsChecked  = _settings.ShowWelcomeOnLaunch;
        OfflineModeChk.IsChecked  = _settings.OfflineMode;
        MemoryEnabledChk.IsChecked = _settings.MemoryEnabled;
        MemorySuggestChk.IsChecked = _settings.MemorySuggest;

        // Agent tools
        ToolsEnabledChk.IsChecked  = _settings.ToolsEnabled;
        WorkspaceFolderBox.Text    = _settings.WorkspaceFolder;
        ConfirmWriteChk.IsChecked  = _settings.RequireConfirmationOnWrite;

        ToolSetCombo.SelectedIndex = Array.IndexOf(_toolSetModes, _settings.ToolSetMode);
        if (ToolSetCombo.SelectedIndex < 0) ToolSetCombo.SelectedIndex = 0;
        UpdateToolSetDesc();
        ToolTieringDisableChk.IsChecked = !_settings.ToolTieringEnabled;

        UpdatePanels();
    }

    // ── Sections ──────────────────────────────────────────────────────────

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section }) return;
        ShowSection(section);
    }

    /// <summary>Shows one section ("ChatSection", "PicturesSection", ...) and highlights its entry.</summary>
    public void ShowSection(string section)
    {
        foreach (var (panel, nav) in new (Control Panel, Button Nav)[]
                 { (ChatSection, NavChat), (PicturesSection, NavPictures), (VoiceSection, NavVoice), (LookSection, NavLook),
                   (ToolsSection, NavTools), (PrivacySection, NavPrivacy) })
        {
            bool on = panel.Name == section;
            panel.IsVisible = on;
            nav.Classes.Set("on", on);
        }
        SectionScroll.Offset = default;
    }

    // ── Panel visibility ──────────────────────────────────────────────────

    private void UpdatePanels()
    {
        if (HybridPanel is null) return;
        bool autoOn = AutoGpuChk.IsChecked == true;
        ManualGpuPanel.IsEnabled = !autoOn;
        ManualGpuPanel.Opacity   = autoOn ? 0.4 : 1.0;
        HybridPanel.IsVisible    = RadioHybrid.IsChecked == true;
        ExtPanel.IsVisible       = RadioExtOllama.IsChecked == true || RadioExtLlamaCpp.IsChecked == true;
        ExtModelPanel.IsVisible  = RadioExtOllama.IsChecked == true;
        // Graphics card choices only apply to the classic engine (the built-in engine sizes itself).
        GpuCard.IsVisible        = RadioExtNone.IsChecked == true;

        bool tieringDisabled  = ToolTieringDisableChk.IsChecked == true;
        ToolSetPanel.IsEnabled = !tieringDisabled;
        ToolSetPanel.Opacity   = tieringDisabled ? 0.4 : 1.0;
    }

    private void ToolTieringDisableChk_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdatePanels();
    }

    private void RadioGpu_Checked(object? sender, RoutedEventArgs e)  { if (!_loading && IsTurnedOn(sender)) UpdatePanels(); }

    // Avalonia 12 raises IsCheckedChanged for both directions; radio handlers only react to the newly chosen one.
    private static bool IsTurnedOn(object? sender) => sender is RadioButton { IsChecked: true };
    private void RadioExt_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || !IsTurnedOn(sender)) return;
        SyncUrlBox();
        UpdatePanels();
    }

    // One URL box is shared by Ollama and llama.cpp. Keep each backend's text in its own field
    // and swap the box contents when the selected radio changes.
    private string _ollamaUrl = "";
    private string _llamaCppUrl = "";
    private BackendType? _urlOwner;   // which backend the box text currently belongs to (null = none shown yet)

    private void SyncUrlBox()
    {
        BackendType? cur = RadioExtOllama.IsChecked == true   ? BackendType.Ollama
                         : RadioExtLlamaCpp.IsChecked == true ? BackendType.LlamaCpp
                         : null;
        if (cur is null || cur == _urlOwner) return;

        var text = ExtUrlBox.Text ?? "";
        if (_urlOwner == BackendType.Ollama)        _ollamaUrl   = text;
        else if (_urlOwner == BackendType.LlamaCpp) _llamaCppUrl = text;

        ExtUrlBox.Text = cur == BackendType.Ollama ? _ollamaUrl : _llamaCppUrl;
        _urlOwner = cur;
    }

    // Original appearance, restored if the dialog closes without saving
    private string _origTheme = "Hearth";
    private int _origFont = 14;
    private bool _saved;
    // The settings as they were when this window opened: Save keeps changes made elsewhere meanwhile
    private readonly System.Collections.Generic.Dictionary<string, string> _openedWith;

    /// <summary>True once Save was pressed (the window then closes).</summary>
    public bool Saved => _saved;

    /// <summary>True when this save switched the chat engine (built-in, classic, Ollama, llama.cpp).</summary>
    public bool BackendTypeChanged { get; private set; }

    /// <summary>
    /// Set by the main window so "Run the dependency check" brings up the one shared checker
    /// instead of a second copy. Without it, this window opens its own.
    /// </summary>
    public Action? OpenSetupRequested { get; set; }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!_saved && !e.Cancel)
        {
            App.ApplyTheme(_origTheme);
            App.ApplyFontSize(_origFont);
        }
    }

    private void AutoGpuChk_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool autoOn = AutoGpuChk.IsChecked == true;
        AutoGpuStatus.IsVisible = autoOn;
        if (autoOn) AutoGpuStatus.Text = BuildAutoGpuStatus();
        UpdatePanels();
    }

    private static string BuildAutoGpuStatus()
    {
        var gpus = GpuInfo.DiscreteGpus;
        if (gpus.Count == 0) return "No discrete GPU detected, so the processor will be used";
        if (gpus.Count == 1) return $"{gpus[0].Name}  ·  {gpus[0].VramBytes / 1_073_741_824.0:F1} GB graphics memory. The best setup is picked when a model loads.";
        long total = 0;
        foreach (var g in gpus) total += g.VramBytes;
        return $"{gpus.Count} GPUs detected  ·  {total / 1_073_741_824.0:F1} GB total. Large models can be split across them.";
    }

    private static readonly string[] _themeNames = ["Hearth", "Dark", "Banana", "Boujee", "Cyberpunk", "Opulent", "HighContrast", "Obsidian"];

    // ── Tool set (index order must match the ComboBoxItems in SettingsWindow.axaml) ──

    private static readonly string[] _toolSetModes = ["Auto", "Basic", "Standard", "Full"];

    private string SelectedToolSetMode() =>
        ToolSetCombo.SelectedIndex >= 0 ? _toolSetModes[ToolSetCombo.SelectedIndex] : "Auto";

    private static readonly string[] _enhanceModes = ["Off", "Soul", "Professional"];
    private static readonly string[] _pauseModes = ["Auto", "Always", "Never"];

    private void PictureEnhanceCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PictureEnhanceDesc is null) return;
        PictureEnhanceDesc.Text = PictureEnhanceCombo.SelectedIndex switch
        {
            1 => "Before painting a /picture or filming in the Video Studio, the soul rewrites your description in its own voice and taste (the Lightbox's polish button asks the soul too). Results vary with its personality, which is half the fun. Needs a chat model loaded.",
            2 => "Before painting a /picture or filming in the Video Studio, your description is rewritten as a detailed, neutral one (for videos: how everything looks, then what happens, in order). The same style whichever soul you're talking with. Needs a chat model loaded.",
            _ => "Pictures and videos are made from exactly the words you type. The Lightbox's polish button still rewrites a prompt when you click it, with the neutral writer.",
        };
    }

    private void PauseChatCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PauseChatDesc is null) return;
        PauseChatDesc.Text = PauseChatCombo.SelectedIndex switch
        {
            1 => "The chat model always steps aside while a picture or video is made, then comes back.",
            2 => "The chat model stays loaded. Pictures share the graphics card with it, so big models can make painting slower.",
            _ => "The chat model steps aside only when it and the picture model don't both fit your graphics card, or Low VRAM is on, then comes back.",
        };
    }

    private void ToolSetCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UpdateToolSetDesc();
    }

    private void UpdateToolSetDesc()
    {
        ToolSetDesc.Text = SelectedToolSetMode() switch
        {
            "Basic"    => "Only the core 8 tools: reading, writing, listing files, math, notes, and the date. Best for small models (under ~5 GB).",
            "Standard" => "Adds editing, appending, folder creation, file details, and PDF/Word reading. Good for mid-size models (~5–15 GB).",
            "Full"     => "All 18 tools, including moving, renaming, copying, deleting, and opening files. Best for larger, more capable models.",
            _          => "Picks the right tool set automatically based on the size of the loaded model.",
        };
    }

    private void ThemeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        App.ApplyTheme(SelectedTheme());
    }

    private string SelectedTheme() =>
        ThemeCombo.SelectedIndex >= 0 ? _themeNames[ThemeCombo.SelectedIndex] : "Hearth";

    private void RadioFont_Checked(object? sender, RoutedEventArgs e)
    {
        if (_loading || !IsTurnedOn(sender)) return;
        App.ApplyFontSize(SelectedFontSize());
    }

    private int SelectedFontSize() =>
        RadioFontSmall.IsChecked  == true ? 12 :
        RadioFontLarge.IsChecked  == true ? 18 : 14;

    // ── Slider labels ─────────────────────────────────────────────────────

    private void GpuLayersSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (GpuLayersLabel is null) return;
        var v = (int)GpuLayersSlider.Value;
        GpuLayersLabel.Text = $"{v} layer{(v == 1 ? "" : "s")}";
    }

    private void ContextAutoChk_Changed(object? sender, RoutedEventArgs e) => ShowContextMode();

    /// <summary>The slider only matters when the memory is set by hand; dim it otherwise.</summary>
    private void ShowContextMode()
    {
        if (ContextManualPanel is null || ContextAutoChk is null) return;
        bool auto = ContextAutoChk.IsChecked == true;
        ContextManualPanel.IsEnabled = !auto;
        ContextManualPanel.Opacity   = auto ? 0.4 : 1.0;
    }

    private void ContextSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ContextLabel is null) return;
        ContextLabel.Text = $"{(int)ContextSlider.Value}";
    }

    private void RepeatSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (RepeatLabel is null) return;
        RepeatLabel.Text = $"{RepeatSlider.Value:F2}";
    }

    // ── Folder browser ────────────────────────────────────────────────────

    private async void BrowseFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your models folder",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                ModelsFolderBox.Text = path;
        }
    }

    // ── More model folders ────────────────────────────────────────────────

    private readonly System.Collections.Generic.List<string> _extraFolders = new();

    private void RenderExtraFolders()
    {
        ExtraFoldersPanel.Children.Clear();
        foreach (var folder in _extraFolders)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var icon = new Controls.HearthIcon { Data = (Avalonia.Media.Geometry?)this.FindResource("IconFolder"), Size = 15,
                                                 VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Avalonia.Thickness(2, 0, 10, 0) };
            var label = new TextBlock { Text = folder, FontSize = 13, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            label[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("TextPrimary");
            ToolTip.SetTip(label, Directory.Exists(folder) ? folder : folder + " (not found right now)");
            if (!Directory.Exists(folder)) label.Opacity = 0.55;
            var remove = new Button { Width = 30, Height = 30, Theme = (Avalonia.Styling.ControlTheme?)this.FindResource("HearthGhost"),
                                      Content = new Controls.HearthIcon { Data = (Avalonia.Media.Geometry?)this.FindResource("IconX"), Size = 13 } };
            ToolTip.SetTip(remove, "Stop looking in this folder (nothing is deleted)");
            var captured = folder;
            remove.Click += (_, _) => { _extraFolders.Remove(captured); RenderExtraFolders(); };
            Grid.SetColumn(label, 1); Grid.SetColumn(remove, 2);
            row.Children.Add(icon); row.Children.Add(label); row.Children.Add(remove);
            ExtraFoldersPanel.Children.Add(row);
        }
        ExtraFoldersPanel.IsVisible = _extraFolders.Count > 0;
    }

    private async void AddFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose another folder with chat models",
            AllowMultiple = false,
        });
        var path = picked.Count >= 1 ? picked[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;
        if (!_extraFolders.Contains(path, StringComparer.OrdinalIgnoreCase)
            && !string.Equals(path.TrimEnd('\\', '/'), (ModelsFolderBox.Text ?? "").Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            _extraFolders.Add(path);
        RenderExtraFolders();
    }

    // ── Save / Cancel ─────────────────────────────────────────────────────

    private (double Gpu, double Context, double Repeat) _slidersAtStart = (double.NaN, double.NaN, double.NaN);

    private void SaveBtn_Click(object? sender, RoutedEventArgs e)
    {
        // This window stays open beside the app, so other settings may have changed meanwhile
        var beforeSave = _settings.Snapshot();
        var valuesBeforeSave = _settings.Copy();

        // Local model settings
        _settings.ModelsFolder  = ModelsFolderBox.Text?.Trim() ?? "";
        _settings.ExtraModelsFolders = new System.Collections.Generic.List<string>(_extraFolders);
        _settings.GpuModeAuto   = AutoGpuChk.IsChecked == true;
        _settings.GpuMode       = RadioCpu.IsChecked == true    ? "CPU"
                                : RadioHybrid.IsChecked == true ? "Hybrid"
                                : "GPU";
        // A slider can't show every saved value (a hand-edited 1024 context, a 0.9 repeat penalty) and snaps it on
        // opening; only a slider the person moved writes its value back
        if (GpuLayersSlider.Value != _slidersAtStart.Gpu) _settings.GpuLayers = (int)GpuLayersSlider.Value;
        if (ContextSlider.Value != _slidersAtStart.Context) _settings.ContextSize = (uint)ContextSlider.Value;
        _settings.ContextAuto  = ContextAutoChk.IsChecked == true;
        if (RepeatSlider.Value != _slidersAtStart.Repeat) _settings.RepeatPenalty = (float)RepeatSlider.Value;

        // External server (the shared URL box belongs to whichever backend is selected)
        SyncUrlBox();
        if (RadioExtOllama.IsChecked == true)
        {
            _settings.BackendType = BackendType.Ollama;
            _settings.OllamaUrl   = ExtUrlBox.Text?.Trim() ?? "";
            _settings.OllamaModel = ExtModelBox.Text?.Trim() ?? "";
        }
        else if (RadioExtLlamaCpp.IsChecked == true)
        {
            _settings.BackendType = BackendType.LlamaCpp;
            _settings.LlamaCppUrl = ExtUrlBox.Text?.Trim() ?? "";
        }
        else if (RadioEngine.IsChecked == true)
        {
            _settings.BackendType = BackendType.BuiltIn;
        }
        else
        {
            _settings.BackendType = BackendType.LLamaSharp;
        }
        _settings.EngineChoiceMade = true;

        // Image gen
        _settings.ImageModelsFolder      = ImageModelsFolderBox.Text?.Trim() ?? "";
        _settings.LoraModelsFolder       = LoraFolderBox.Text?.Trim() ?? "";
        _settings.VaeModelsFolder        = VaeFolderBox.Text?.Trim() ?? "";
        _settings.TextEncodersFolder     = TextEncodersFolderBox.Text?.Trim() ?? "";
        _settings.ControlNetModelsFolder = ControlNetFolderBox.Text?.Trim() ?? "";
        _settings.GenerationsFolder      = GenerationsFolderBox.Text?.Trim() ?? "";

        _settings.ChatFontSize        = SelectedFontSize();
        _settings.ThemeName           = SelectedTheme();
        _settings.ShowWelcomeOnLaunch = ShowWelcomeChk.IsChecked  == true;
        _settings.GentleAnimations    = GentleAnimChk.IsChecked   == true;
        _settings.ClassicPictureEngine = ClassicPictureChk.IsChecked == true;
        _settings.SoulCanPaint         = SoulPaintsChk.IsChecked == true;
        _settings.PictureEnhancement   = _enhanceModes[Math.Max(0, PictureEnhanceCombo.SelectedIndex)];
        _settings.PauseChatWhilePainting = _pauseModes[Math.Max(0, PauseChatCombo.SelectedIndex)];
        SaveVoiceValues();
        _settings.OfflineMode         = OfflineModeChk.IsChecked  == true;
        ReadMemoryToggle();

        // Agent tools
        _settings.ToolsEnabled               = ToolsEnabledChk.IsChecked  == true;
        _settings.WorkspaceFolder            = WorkspaceFolderBox.Text?.Trim() ?? "";
        _settings.RequireConfirmationOnWrite = ConfirmWriteChk.IsChecked   == true;
        _settings.ToolSetMode                = SelectedToolSetMode();
        _settings.ToolTieringEnabled          = ToolTieringDisableChk.IsChecked != true;

        _settings.KeepChangesMadeElsewhere(_openedWith, beforeSave, valuesBeforeSave);
        BackendTypeChanged = _settings.BackendType != valuesBeforeSave.BackendType;
        App.ApplyFontSize(_settings.ChatFontSize);
        App.ApplyTheme(_settings.ThemeName);
        try { _settings.Save(); }
        catch (Exception ex)
        {
            // Another program holding the file, or a full disk: say so and stay open, so nothing chosen here is lost
            Title = "Settings: couldn't save just now";
            SaveProblem.Text = $"Your settings couldn't be saved ({ex.Message}). They're used for now; press Save again in a moment.";
            SaveProblem.IsVisible = true;
            return;
        }
        _saved = true;
        Close(true);
    }

    private void CancelBtn_Click(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>Copies the memory switches onto the settings object. Does not write the settings file.</summary>
    private void ReadMemoryToggle()
    {
        _settings.MemoryEnabled = MemoryEnabledChk.IsChecked == true;
        _settings.MemorySuggest = MemorySuggestChk.IsChecked == true;
    }

    // ── Image models folder browser ───────────────────────────────────────

    private async void BrowseImageFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your image models folder",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                ImageModelsFolderBox.Text = path;
        }
    }

    private async void BrowseLoraFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your LoRA models folder",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                LoraFolderBox.Text = path;
        }
    }

    private async void BrowseVaeFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your VAE models folder",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                VaeFolderBox.Text = path;
        }
    }

    private async void BrowseTextEncodersFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your text encoders folder (CLIP-L, CLIP-G, T5-XXL)",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                TextEncodersFolderBox.Text = path;
        }
    }

    private async void BrowseControlNetFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your ControlNet models folder",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                ControlNetFolderBox.Text = path;
        }
    }

    private async void BrowseGenerationsFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select folder to auto-save generated images",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                GenerationsFolderBox.Text = path;
        }
    }

    private async void BrowseWorkspaceFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select workspace folder for agent file tools",
            AllowMultiple = false
        });

        if (folder.Count >= 1)
        {
            var path = folder[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                WorkspaceFolderBox.Text = path;
        }
    }

    // ── Diagnostics ───────────────────────────────────────────────────────

    private void DiagnosticsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (OpenSetupRequested is { } open) { open(); return; }
        Helpers.ToolWindows.Show(new SetupWindow(_settings), this);
    }
}
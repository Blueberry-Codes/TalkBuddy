using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// The Video Studio: short clips made on this computer with a video model (Wan), run by the
/// built-in picture engine in its own process. Four kinds of clip: Describe (words only), From a
/// picture, First and last, and Keep going (a take continued from its last frame and joined on).
/// Every take is saved as an animated WebP with a recipe beside it, and plays in the studio's own
/// player. It's an ordinary window (Helpers/ToolWindows): the chat and the Lightbox stay usable,
/// and while it films the owner reports it busy so nothing else grabs the graphics card.
/// This file: setup, the tabs, the model, shapes and sizes, length and quality, the estimate.
/// The player, takes, styles and filming live in the other VideoStudioWindow.*.cs files.
/// </summary>
public partial class VideoStudioWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly Func<Task> _prepareGpu;
    private readonly Action<bool> _busyChanged;
    private readonly Func<string?> _gpuBusyReason;

    private string _mode = "describe";
    private IReadOnlyList<VideoModels.Model> _models = [];
    private bool _loadingChoices;

    /// <summary>Opens the Lightbox (set by the main window).</summary>
    public Action? OpenLightboxRequested { get; set; }

    /// <summary>The album button: the whole album (the Album window). Without it, the folder opens in Explorer.</summary>
    public Action? OpenAlbumRequested { get; set; }

    /// <summary>Something in the album changed elsewhere (the Album window deleted a clip): look again.</summary>
    public void AlbumChangedElsewhere() => RefreshAlbum();

    /// <summary>Opens the online helper on its downloads (set by the main window; null when offline).</summary>
    public Action? GetModelsRequested { get; set; }

    /// <summary>
    /// Asks the online helper for helper files by download id, for the named model (set by the main window;
    /// null when offline). TalkBuddy itself never downloads.
    /// </summary>
    public Action<IReadOnlyList<string>, string>? GetHelperFilesRequested { get; set; }

    /// <summary>
    /// Prompt enhancement (set by the main window, which owns the chat model): turns the person's words into a
    /// detailed description to film. Its answer's Text is null when the words should be filmed as typed.
    /// </summary>
    public Func<VideoDescribeRequest, Action<string>, CancellationToken, Task<VideoDescription>>? DescribeRequested { get; set; }

    /// <summary>Set after Get the missing files: the folders are looked at again when the studio comes back to the front.</summary>
    private bool _awaitingHelperFiles;
    private IReadOnlyList<string> _missingIds = [];

    public VideoStudioWindow() : this(new AppSettings(), () => { }, () => Task.CompletedTask, _ => { }, () => null) { }

    public VideoStudioWindow(AppSettings settings, Action saveSettings, Func<Task> prepareGpu,
        Action<bool> busyChanged, Func<string?> gpuBusyReason)
    {
        InitializeComponent();
        Helpers.HeaderFit.Attach(StudioHeader, 2, [], FilmingLabel, ModelChipText);
        _settings = settings;
        _saveSettings = saveSettings;
        _prepareGpu = prepareGpu;
        _busyChanged = busyChanged;
        _gpuBusyReason = gpuBusyReason;
        WorkingOrb.Animate = Motion.Enabled;

        _player.Tick += (_, _) => NextFrame();
        _clock.Tick += (_, _) => ElapsedText.Text = Elapsed();
        ScrubSlider.PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) DrawJoinMarks(); };
        PromptBox.TextChanged += (_, _) => { if (!_loadingChoices) _prompts[_mode] = PromptBox.Text ?? ""; };

        LoadChoices();
        Opened += (_, _) =>
        {
            Rescan();
            RefreshAlbum();
            RefreshTakes();
            RefreshPlayerButtons();
            RefreshEnhanceHint();
            PromptBox.Focus();
        };
        // Back from the online helper: the downloaded helper files count straight away
        Activated += (_, _) =>
        {
            _engineBuild = null;    // the online helper may have installed a newer engine
            RefreshEnhanceHint();   // Settings may have changed meanwhile
            if (!_awaitingHelperFiles || IsWorking) return;
            Rescan();
            if (_missingIds.Count > 0) return;
            _awaitingHelperFiles = false;
            if (CurrentModel is { } ready) SetStatus($"The files are here. {ready.Name} is ready to film.");
        };
        Closing += (_, _) => _cts?.Cancel();
        Closed += (_, _) => Cleanup();
    }

    /// <summary>The folder clips and pictures are saved in (the Lightbox's album).</summary>
    private string AlbumFolder => string.IsNullOrEmpty(_settings.GenerationsFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Generations")
        : _settings.GenerationsFolder;

    // ── Remembered choices ──────────────────────────────────────────────────

    private string _shapeId = "wide";
    private int _seconds = 3;
    private string _quality = "balanced";
    private readonly Dictionary<string, string> _prompts = new()
    {
        ["describe"] = "", ["picture"] = "", ["firstlast"] = "", ["keep"] = "",
    };

    private void LoadChoices()
    {
        _loadingChoices = true;
        _mode = _settings.VideoMode is "describe" or "picture" or "firstlast" or "keep" ? _settings.VideoMode : "describe";
        _shapeId = VideoModels.ShapeById(_settings.VideoShape).Id;
        _seconds = _settings.VideoSeconds is 2 or 3 or 5 ? _settings.VideoSeconds : 3;
        _quality = _settings.VideoQuality is "quick" or "balanced" or "best" ? _settings.VideoQuality : "balanced";
        NegBox.Text = _settings.VideoNegativePrompt;
        _loadingChoices = false;
        RefreshMode();
    }

    private void SaveChoices()
    {
        _settings.VideoMode = _mode;
        _settings.VideoShape = _shapeId;
        _settings.VideoSeconds = _seconds;
        _settings.VideoQuality = _quality;
        _settings.VideoNegativePrompt = NegBox.Text?.Trim() ?? "";
        try { _saveSettings(); } catch { }
    }

    private int SizeIndex(string shapeId) =>
        _settings.VideoShapeSizes.TryGetValue(shapeId, out var i) && i is >= 0 and <= 2 ? i : 1;

    // ── The tabs ────────────────────────────────────────────────────────────

    private void ModeTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode } || IsWorking) return;
        SetMode(mode);
    }

    private void SetMode(string mode)
    {
        _mode = mode;
        RefreshMode();
        SaveChoices();
    }

    private void RefreshMode()
    {
        foreach (var (tab, mode) in new[] { (DescribeTab, "describe"), (PictureTab, "picture"), (FirstLastTab, "firstlast"), (KeepTab, "keep") })
            tab.Theme = (Avalonia.Styling.ControlTheme?)this.FindResource(mode == _mode ? "HearthTabOn" : "HearthTab");

        StartPicPanel.IsVisible = _mode == "picture";
        FirstLastPanel.IsVisible = _mode == "firstlast";
        KeepPanel.IsVisible = _mode == "keep";
        (PromptLabel.Text, PromptBox.PlaceholderText) = _mode switch
        {
            "picture"   => ("What should move?", "For example: the waves roll in and the clouds drift"),
            "firstlast" => ("How does it get from the first picture to the last? (optional)", "For example: the sun sets and night falls"),
            "keep"      => ("What happens next?", "For example: the lantern rises and the first stars come out"),
            _           => ("What happens?", "For example: a paper lantern drifts up over a lake at dusk"),
        };
        _loadingChoices = true;
        PromptBox.Text = _prompts[_mode];
        _loadingChoices = false;
        LengthLabel.Text = _mode == "keep" ? "Add" : "Length";
        RefreshStartPictures();
        RefreshKeep();
        RefreshModel();
        RefreshShapes();
        RefreshChoices();
        RefreshStylesUi();
    }

    // ── The model ───────────────────────────────────────────────────────────

    private static VideoModels.Ability NeedFor(string mode) => mode switch
    {
        "picture" or "keep" => VideoModels.Ability.FromPicture,
        "firstlast" => VideoModels.Ability.FirstLast,
        _ => VideoModels.Ability.Describe,
    };

    /// <summary>The model this tab films with (picked by itself), or null when none can.</summary>
    private VideoModels.Model? CurrentModel => VideoModels.Pick(_models, NeedFor(_mode), _settings.LastVideoModelName, m => _readyPaths.Contains(m.Path));

    /// <summary>The models that have all their helper files (worked out on each scan).</summary>
    private HashSet<string> _readyPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files in the video folder that aren't usable video models, with why (shown in the model menu).</summary>
    private IReadOnlyList<(string File, string Why)> _unusable = [];

    private void Rescan()
    {
        var survey = VideoModels.Look(_settings);
        _models = survey.Models;
        _unusable = survey.Unusable;
        _readyPaths = new(_models.Where(m => VideoModels.SetupFor(m, _settings).Ready).Select(m => m.Path), StringComparer.OrdinalIgnoreCase);
        _styles = VideoStyles.Find(_settings);
        // The chosen styles point at the old list's entries: map them onto the new ones by file (dropping any that went)
        for (int i = _chosen.Count - 1; i >= 0; i--)
        {
            var fresh = _styles.FirstOrDefault(s => string.Equals(s.File, _chosen[i].Style.File, StringComparison.OrdinalIgnoreCase));
            if (fresh is null) _chosen.RemoveAt(i);
            else _chosen[i] = (fresh, _chosen[i].Strength);
        }
        RefreshModel();
        RefreshStylesUi();
        RefreshChoices();
    }

    private void RefreshModel()
    {
        var model = CurrentModel;
        ModelChipText.Text = model?.Name ?? (_models.Count == 0 ? "no video model yet" : "none for this tab");

        // The model list in the chip's menu
        ModelsPanel.Children.Clear();
        ModelsPanel.Children.Add(new TextBlock { Text = "Video models", Classes = { "label" } });
        if (_models.Count == 0)
        {
            ModelsPanel.Children.Add(new TextBlock
            {
                Classes = { "hint" },
                Text = $"None yet. Put a Wan model (for example Wan2.2-TI2V-5B, about 5 GB) in {VideoModels.Folder(_settings)}.",
            });
        }
        foreach (var m in _models)
        {
            var setup = VideoModels.SetupFor(m, _settings);
            bool current = ReferenceEquals(m, model) || m.Path == model?.Path;
            bool fitsTab = m.Can(NeedFor(_mode));
            var can = new List<string>();
            if (m.Can(VideoModels.Ability.Describe)) can.Add("Describe");
            if (m.Can(VideoModels.Ability.FromPicture)) can.Add("From a picture, Keep going");
            if (m.Can(VideoModels.Ability.FirstLast)) can.Add("First and last");
            if (m.MakesSound && setup.Sound.Length > 0) can.Add("with sound");
            var note = string.Join(" · ", can);
            if (!m.Tested) note += " · not tried with TalkBuddy yet";
            var box = new StackPanel { Spacing = 3 };
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            top.Children.Add(new TextBlock
            {
                Text = m.Name, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Res("TextPrimary"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0),   // long names wrap instead of running under the chip
            });
            var chip = new TextBlock
            {
                Text = setup.Ready ? "Ready" : "Needs files", FontSize = 10.5, FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse(setup.Ready ? "#7FC88C" : "#E8B54A")), VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(chip, 1);
            top.Children.Add(chip);
            box.Children.Add(top);
            box.Children.Add(new TextBlock { Text = note, Classes = { "hint" } });
            if (m.Note.Length > 0) box.Children.Add(new TextBlock { Text = m.Note, Classes = { "hint" }, TextWrapping = TextWrapping.Wrap });
            if (!setup.Ready) box.Children.Add(new TextBlock { Text = "Also needs " + setup.Missing + ".", Classes = { "hint" }, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#E8B54A")) });
            if (!fitsTab) box.Children.Add(new TextBlock { Text = "Can't make this tab's kind of clip.", Classes = { "hint" }, TextWrapping = TextWrapping.Wrap });
            bool soundMissing = m.MakesSound && setup.Sound.Length == 0;
            if (soundMissing)
                box.Children.Add(new TextBlock { Text = "Its sound needs the LTX-2.3 sound VAE (0.36 GB). Without it, its clips are silent.", Classes = { "hint" }, TextWrapping = TextWrapping.Wrap });

            // Clicking a model picks it for this tab (and the next time); one that can't make this tab's clips can't be picked here
            var pick = new Button
            {
                Theme = ThemeOf("HearthRow"), Content = box, IsEnabled = fitsTab && !IsWorking,
                Opacity = fitsTab ? 1 : 0.55, Tag = m.Path,
            };
            ToolTip.SetTip(pick, current ? "Filming with this one" : fitsTab ? "Film with this one" : "Pick another tab to use this one");
            pick.Click += PickModel_Click;
            var entry = new StackPanel();
            entry.Children.Add(pick);
            if (setup.MissingIds.Count > 0 && GetHelperFilesRequested is not null)
            {
                var get = new Button
                {
                    Theme = ThemeOf("HearthPill"), Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(12, 0, 12, 10), Tag = m.Path,
                    Content = IconText("IconDownload", setup.MissingIds.Count == 1 ? "Get the missing file" : "Get the missing files"),
                };
                ToolTip.SetTip(get, "Opens the online helper with the missing files ready to download");
                get.Click += GetFilesForEntry_Click;
                entry.Children.Add(get);
            }
            else if (soundMissing && GetHelperFilesRequested is not null)
            {
                var getSound = new Button
                {
                    Theme = ThemeOf("HearthPill"), Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(12, 0, 12, 10), Tag = m.Path,
                    Content = IconText("IconDownload", "Get its sound file"),
                };
                ToolTip.SetTip(getSound, "Opens the online helper with the sound VAE ready to download");
                getSound.Click += GetSoundForEntry_Click;
                entry.Children.Add(getSound);
            }
            ModelsPanel.Children.Add(new Border
            {
                Child = entry, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), ClipToBounds = true,
                Background = current ? Res("AccentSoftBg") : Brushes.Transparent,
                BorderBrush = current ? Res("AccentBorder") : Res("GlassEdge"),
            });
        }
        if (_unusable.Count > 0)
        {
            // Files that are here but can't film: say what they are instead of leaving them out silently
            ModelsPanel.Children.Add(new TextBlock { Text = "Also in the folder", Classes = { "label" }, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var (file, why) in _unusable)
                ModelsPanel.Children.Add(new TextBlock
                {
                    Text = $"{file}: {why}.", Classes = { "hint" }, TextWrapping = TextWrapping.Wrap,
                });
        }
        ModelsPanel.Children.Add(new TextBlock
        {
            Text = "Click a model to film with it. Otherwise TalkBuddy picks one that can make this tab's kind of clip.",
            Classes = { "hint" }, TextWrapping = TextWrapping.Wrap,
        });
        if (GetModelsRequested is not null)
        {
            var get = new Button { Theme = ThemeOf("HearthPill"), Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Left };
            get.Content = IconText("IconDownload", "Get video models in the online helper");
            get.Click += GetModelsBtn_Click;
            ModelsPanel.Children.Add(get);
        }

        // A tab whose kind of clip no model here can make says so, in the dock
        string? need = null;
        if (_models.Count == 0)
            need = $"No video model yet. Put a Wan model (for example Wan2.2-TI2V-5B, about 5 GB) in {VideoModels.Folder(_settings)}.";
        else if (model is null)
            need = _mode switch
            {
                "firstlast" => "First and last needs a model that can do it. None of the video models here can.",
                "describe" => "None of the video models here can film from words alone.",
                _ => "None of the video models here can start from a picture.",
            };
        else if (VideoModels.SetupFor(model, _settings) is { Ready: false } setupNeeded)
            need = $"{model.Name} also needs {setupNeeded.Missing}.";
        _missingIds = model is not null && need is not null ? VideoModels.SetupFor(model, _settings).MissingIds : [];
        bool getFiles = _missingIds.Count > 0 && GetHelperFilesRequested is not null;
        NeedModelPanel.IsVisible = need is not null;
        NeedModelText.Text = need ?? "";
        GetFilesBtn.IsVisible = getFiles;
        GetFilesText.Text = _missingIds.Count == 1 ? "Get the missing file" : "Get the missing files";
        GetModelsBtn.IsVisible = GetModelsRequested is not null && !getFiles;
    }

    private void GetModelsBtn_Click(object? sender, RoutedEventArgs e)
    {
        ModelChip.Flyout?.Hide();
        GetModelsRequested?.Invoke();
    }

    private void GetFilesBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentModel is { } model) GetFilesFor(model);
    }

    /// <summary>A model in the menu picked: it films this tab (and is remembered for next time).</summary>
    private void PickModel_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || IsWorking) return;
        if (_models.FirstOrDefault(m => m.Path == path) is not { } model || !model.Can(NeedFor(_mode))) return;
        ModelChip.Flyout?.Hide();
        if (model.Path == CurrentModel?.Path) return;
        _settings.LastVideoModelName = model.FileName;
        _saveSettings();
        RefreshModel();
        RefreshStylesUi();
        RefreshChoices();
        SetStatus(VideoModels.SetupFor(model, _settings).Ready ? $"Filming with {model.Name}." : $"{model.Name} picked. It still needs a few files.");
    }

    private void GetFilesForEntry_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && _models.FirstOrDefault(m => m.Path == path) is { } model)
        {
            ModelChip.Flyout?.Hide();
            GetFilesFor(model);
        }
    }

    private void GetSoundForEntry_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || _models.FirstOrDefault(m => m.Path == path) is not { } model
            || GetHelperFilesRequested is null || VideoModels.LtxSound.DownloadId is not { } id) return;
        ModelChip.Flyout?.Hide();
        _awaitingHelperFiles = true;
        GetHelperFilesRequested.Invoke([id], model.Name);
        SetStatus("The online helper is opening with the sound file ready. Press Download there; when it's done, new clips come with sound.");
    }

    private void GetFilesFor(VideoModels.Model model)
    {
        var ids = VideoModels.SetupFor(model, _settings).MissingIds;
        if (ids.Count == 0 || GetHelperFilesRequested is null) return;
        _awaitingHelperFiles = true;
        GetHelperFilesRequested.Invoke(ids, model.Name);
        SetStatus("The online helper is opening with the missing files ready. Press Download in each window there. "
                + "When they're done, come back here and the studio picks them up by itself.");
    }

    private void LightboxBtn_Click(object? sender, RoutedEventArgs e) => OpenLightboxRequested?.Invoke();

    // ── Shapes and sizes ────────────────────────────────────────────────────

    /// <summary>The shape a new clip gets: Describe chooses; pictures and takes decide it elsewhere.</summary>
    private VideoModels.Shape TargetShape()
    {
        switch (_mode)
        {
            case "picture" when PictureSize(_startPicture) is { } s1: return VideoModels.ShapeFor(s1.W, s1.H);
            case "firstlast" when PictureSize(_firstPicture) is { } s2: return VideoModels.ShapeFor(s2.W, s2.H);
            case "keep" when _selected is not null: return VideoModels.ShapeFor(_selected.Width, _selected.Height);
            default: return VideoModels.ShapeById(_shapeId);
        }
    }

    /// <summary>The size a new clip gets (Keep going always keeps its take's own size).</summary>
    private (int W, int H) TargetSize()
    {
        if (_mode == "keep" && _selected is not null) return (_selected.Width, _selected.Height);
        var shape = TargetShape();
        var size = shape.Sizes[SizeIndex(shape.Id)];
        return (size.Width, size.Height);
    }

    private void RefreshShapes()
    {
        bool describe = _mode == "describe";
        ShapeRow.IsVisible = describe;
        SizeRow.IsVisible = !describe;

        if (describe)
        {
            ShapeRow.Children.Clear();
            ShapeRow.Children.Add(new TextBlock { Text = "Shape", Classes = { "hint" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            foreach (var shape in VideoModels.Shapes)
            {
                bool on = shape.Id == _shapeId;
                var size = shape.Sizes[SizeIndex(shape.Id)];
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                double k = 14.0 / Math.Max(shape.Aspect, 1 / shape.Aspect);
                content.Children.Add(new Border
                {
                    Width = Math.Round(shape.Aspect >= 1 ? 14 * Math.Min(1.3, shape.Aspect / 1.6) + 4 : k * shape.Aspect + 2),
                    Height = Math.Round(shape.Aspect >= 1 ? (14 * Math.Min(1.3, shape.Aspect / 1.6) + 4) / shape.Aspect : 14),
                    BorderThickness = new Thickness(1.5), BorderBrush = Res(on ? "TextAccent" : "TextSecondary"),
                    CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center,
                });
                content.Children.Add(new TextBlock { Text = shape.Label, VerticalAlignment = VerticalAlignment.Center });
                if (on)
                {
                    content.Children.Add(new TextBlock { Text = $"{size.Width} × {size.Height}", Foreground = Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Center });
                    content.Children.Add(new HearthIcon { Data = Geometry("IconChevronUp"), Size = 11, StrokeWidth = 2.4, VerticalAlignment = VerticalAlignment.Center });
                }
                var btn = new Button
                {
                    Theme = ThemeOf("HearthPill"), Classes = { "small" }, Margin = new Thickness(0, 0, 6, 0), Content = content, Tag = shape.Id,
                };
                btn.Classes.Set("on", on);
                ToolTip.SetTip(btn, $"{shape.Label} ({shape.Ratio}). Click for sizes.");
                btn.Flyout = SizeFlyout(shape);
                btn.Click += (_, _) =>
                {
                    if (IsWorking || _shapeId == shape.Id) return;
                    _shapeId = shape.Id;
                    SaveChoices();
                    // the flyout opens on this same click; the pills are rebuilt once it closes
                };
                ShapeRow.Children.Add(btn);
            }
        }
        else
        {
            var shape = TargetShape();
            var (w, h) = TargetSize();
            var size = shape.Sizes[SizeIndex(shape.Id)];
            ShapeNoteText.Text = _mode switch
            {
                "picture" => $"Shape follows the picture: {shape.Label.ToLowerInvariant()} ({shape.Ratio})",
                "firstlast" => $"Shape follows the first picture: {shape.Label.ToLowerInvariant()} ({shape.Ratio})",
                _ => _selected is null ? "Pick a take to continue" : $"Same shape and size as Take {_selected.N}: {w} × {h}",
            };
            SizePickBtn.IsVisible = _mode != "keep";
            SizePickText.Text = $"{size.Width} × {size.Height} · {size.Name}";
            FillSizeOptions(SizePickPanel, shape, () => SizePickBtn.Flyout?.Hide());
        }
        ShowSizeInfo();
    }

    private Flyout SizeFlyout(VideoModels.Shape shape)
    {
        var panel = new StackPanel { Width = 290, Spacing = 2, Margin = new Thickness(2) };
        var flyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedLeft, Content = panel };
        flyout.Opening += (_, _) => FillSizeOptions(panel, shape, flyout.Hide);
        flyout.Closed += (_, _) => Dispatcher.UIThread.Post(RefreshShapesAndChoices);
        return flyout;
    }

    private void RefreshShapesAndChoices() { RefreshShapes(); RefreshChoices(); }

    /// <summary>A shape's three sizes, each with what it's good for and roughly how long it takes.</summary>
    private void FillSizeOptions(StackPanel panel, VideoModels.Shape shape, Action close)
    {
        panel.Children.Clear();
        panel.Children.Add(new TextBlock { Text = $"{shape.Label} · {shape.Ratio}", Classes = { "label" }, Margin = new Thickness(10, 6, 10, 4) });
        int chosen = SizeIndex(shape.Id);
        int frames = FramesForChoice();
        var model = CurrentModel;
        for (int i = 0; i < shape.Sizes.Count; i++)
        {
            var size = shape.Sizes[i];
            int index = i;
            var minutes = VideoModels.EstimateMinutes(size.Width, size.Height, frames, Steps(), model, EngineBuild);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            row.Children.Add(new HearthIcon
            {
                Data = Geometry("IconCheck"), Size = 14, StrokeWidth = 2.6, Opacity = i == chosen ? 1 : 0,
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                [TextElement.ForegroundProperty] = Res("TextAccent"),
            });
            var words = new StackPanel { Spacing = 1 };
            words.Children.Add(new TextBlock { Text = size.Name, FontWeight = FontWeight.SemiBold, FontSize = 13 });
            words.Children.Add(new TextBlock { Text = $"{size.Note} · {VideoModels.FormatEstimate(minutes)}", Classes = { "hint" }, FontSize = 11.5 });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            var px = new TextBlock { Text = $"{size.Width} × {size.Height}", FontSize = 12, Foreground = Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(px, 2);
            row.Children.Add(px);
            var btn = new Button
            {
                Theme = ThemeOf("HearthRow"), Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 8),
                Background = i == chosen ? Res("AccentSoftBg") : Brushes.Transparent,
            };
            btn.Click += (_, _) =>
            {
                _settings.VideoShapeSizes[shape.Id] = index;
                SaveChoices();
                close();
                RefreshShapesAndChoices();
            };
            panel.Children.Add(btn);
        }
    }

    /// <summary>The "More" sheet's size line, and the frame rate of the model in use (Wan 16, LTX and Hunyuan 24).</summary>
    private void ShowSizeInfo()
    {
        SizeInfoText.Text = SizeInfo();
        FpsText.Text = $"{(CurrentModel?.Family ?? VideoModels.WanFamily).Fps:0.#} frames a second, the model's own speed.";
    }

    private string SizeInfo()
    {
        var (w, h) = TargetSize();
        int frames = _mode == "keep" && _selected is not null ? _selected.Frames + FramesForChoice() - 1 : FramesForChoice();
        return $"{w} × {h}, {frames} frames";
    }

    // ── Length, quality, the estimate ───────────────────────────────────────

    /// <summary>Frames for the chosen length at the model's own speed and frame rule (Wan 16 fps 4n+1, LTX 24 fps 8n+1...).</summary>
    private int FramesForChoice()
    {
        var family = CurrentModel?.Family ?? VideoModels.WanFamily;
        return VideoModels.FramesFor(_seconds, family.Fps, family.FrameStep);
    }

    /// <summary>
    /// Steps for this clip: a speed-up style's, a quick-by-design model's own, or the model's Balanced
    /// count scaled for Quick and Best (Wan: 12, 20, 30).
    /// </summary>
    private int Steps()
    {
        if (ActiveSpeedUp() is { } fast) return fast.Steps;
        var model = CurrentModel;
        if (model is { FixedSteps: true }) return model.Steps;
        int balanced = model?.Steps ?? 20;
        return _quality switch
        {
            "quick" => (int)Math.Round(balanced * 0.6),
            "best" => (int)Math.Round(balanced * 1.5),
            _ => balanced,
        };
    }

    private void LenBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string t } || IsWorking) return;
        _seconds = int.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
        SaveChoices();
        RefreshChoices();
    }

    private void QualityBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string q } || IsWorking) return;
        _quality = q;
        SaveChoices();
        RefreshChoices();
    }

    private void RefreshChoices()
    {
        foreach (var (btn, s) in new[] { (Len2Btn, 2), (Len3Btn, 3), (Len5Btn, 5) }) btn.Classes.Set("on", s == _seconds);
        foreach (var (btn, q) in new[] { (QuickBtn, "quick"), (BalancedBtn, "balanced"), (BestBtn, "best") }) btn.Classes.Set("on", q == _quality);

        var fast = ActiveSpeedUp();
        var quickModel = fast is null && CurrentModel is { FixedSteps: true } m ? m : null;
        QualityPanel.IsVisible = fast is null && quickModel is null;
        SpeedUpText.IsVisible = fast is not null || quickModel is not null;
        if (fast is not null) SpeedUpText.Text = $"{fast.Name} speeds it up: {fast.Steps} steps";
        else if (quickModel is not null) SpeedUpText.Text = $"{quickModel.Name} is made to be quick: {quickModel.Steps} steps";

        RefreshKeep();
        ShowSizeInfo();
        RefreshFilmButton();
    }

    /// <summary>A quiet note beside "What happens?" while prompt enhancement is on (Settings, Pictures).</summary>
    private void RefreshEnhanceHint()
    {
        var setting = _settings.PictureEnhancement;
        EnhanceHintPanel.IsVisible = DescribeRequested is not null && VideoPromptWriter.IsOn(setting);
        EnhanceHint.Text = setting == "Soul"
            ? "The soul writes its own description from your words before filming"
            : "Your words become a detailed description before filming";
        ToolTip.SetTip(EnhanceHintPanel, "Prompt enhancement is on (Settings, Pictures). It needs a chat model. Descriptions of "
            + $"{VideoPromptWriter.DetailedWords} words or more are filmed as written, and each take shows the description it was filmed from.");
    }

    private void RefreshFilmButton()
    {
        var model = CurrentModel;
        bool ready = model is not null && VideoModels.SetupFor(model, _settings).Ready && PictureEngineHost.FindServer() is not null;
        bool needsTake = _mode == "keep" && (_selected is null || _selected.Enhanced);
        FilmBtn.IsEnabled = IsWorking || (ready && !needsTake);
        FilmText.Text = IsWorking ? "Stop" : "Film it";
        FilmIcon.Data = Geometry(IsWorking ? "IconStop" : "IconFilm");

        if (PictureEngineHost.FindServer() is null)
            EstimateText.Text = "Needs the built-in picture engine (the online helper installs it)";
        else if (!ready)
            EstimateText.Text = "";
        else if (needsTake)
            EstimateText.Text = _selected is { Enhanced: true } ? "An enhanced take is too big to continue: pick the one it came from" : "Pick a take to continue";
        else
        {
            var (w, h) = TargetSize();
            int frames = FramesForChoice();
            var estimate = VideoModels.FormatEstimate(VideoModels.EstimateMinutes(w, h, frames, Steps(), model, EngineBuild));
            EstimateText.Text = model is { Tested: false } && !model.IsWan
                ? $"A rough guess: {estimate} on an RTX 5070-class card (this model hasn't been timed with TalkBuddy yet)"
                : estimate.Replace("about", "About") + " on an RTX 5070-class card"
                  + (VideoModels.IsHeavy(w, h, frames, model?.Family.FrameStep ?? 4) ? ". Big clip: shorter or smaller is much quicker" : "");
        }
    }

    // ── Small helpers ───────────────────────────────────────────────────────

    private int? _engineBuild;
    /// <summary>The picture engine's build, for the time estimate (older builds develop frames more slowly).</summary>
    private int EngineBuild => _engineBuild ??= PictureEngineHost.CurrentBuild();

    private IBrush? Res(string key) => this.FindResource(key) as IBrush;
    private Avalonia.Styling.ControlTheme? ThemeOf(string key) => this.FindResource(key) as Avalonia.Styling.ControlTheme;
    private Geometry? Geometry(string key) => this.FindResource(key) as Geometry;

    private StackPanel IconText(string icon, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new HearthIcon { Data = Geometry(icon), Size = 13, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void AlbumFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (OpenAlbumRequested is { } album) album();
        else OpenFolder(AlbumFolder, null);
    }

    private static void OpenFolder(string folder, string? select)
    {
        if (select is not null && File.Exists(select)) FileLocation.Show(select);
        else FileLocation.Open(folder);
    }

    private void Cleanup()
    {
        IsClosedWindow = true;
        _clock.Stop();
        StopPlayback();
        _engine?.Dispose();
        _engine = null;
        StageImage.Source = null;
        foreach (var t in _takes) t.Thumb?.Dispose();
        ClearAlbumThumbs();
        DisposePictureThumbs();
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using TalkBuddy.Controls;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// Smart defaults: apply the model family's recommended resolution / steps / CFG / sampler.
// Runs automatically when a different model is picked, and from the 🎯 Best for Model button.
public partial class ImageGenWindow
{
    // ── Matching helper files ───────────────────────────────────────────────

    /// <summary>
    /// Asks the online helper to fetch helper files (download ids from <see cref="PartDetective.DownloadIds"/>)
    /// for the named model. The main window sets it; TalkBuddy itself never downloads anything.
    /// </summary>
    public Action<IReadOnlyList<string>, string>? GetHelperFilesRequested { get; set; }

    /// <summary>
    /// Asks the online helper to fetch one helper file (id, for which model) and save it beside a file of the person's
    /// own (a text encoder's picture reader goes beside the encoder, named after it). The main window sets it.
    /// </summary>
    public Action<string, string, string>? GetHelperFileBesideRequested { get; set; }

    /// <summary>True while "Get it" buttons may show: online features on and the helper installed.</summary>
    public Func<bool>? CanGetHelperFiles { get; set; }

    /// <summary>
    /// Asks the online helper to open on its Picture engine card. The string is the family that needs it
    /// ("" when there isn't one). TalkBuddy itself never downloads. The main window sets this, and only calls
    /// the helper while online features are on.
    /// </summary>
    public Action<string>? CheckPictureEngineRequested { get; set; }

    /// <summary>The picture-engine build last shown on this Lightbox, so coming back from the helper can refresh the note.</summary>
    private int _engineBuildSeen = -1;

    /// <summary>Set after "Get it": the folders are looked at again when this window comes back to the front.</summary>
    private bool _awaitingHelperFiles;

    /// <summary>The rows "What it needs" shows now (empty for all-in-one models).</summary>
    private IReadOnlyList<NeedRow> _needRows = [];

    /// <summary>
    /// When a diffusion-only model is picked, chooses the VAE and text encoders it needs from what's in
    /// the folders, by what the files are inside (<see cref="PartDetective"/>), with the old name rules
    /// for files that can't be read. A choice is only replaced by a better fit, and slots the model
    /// doesn't use are cleared, so a leftover T5 or CLIP from another model isn't handed to the engine.
    /// Returns a short "Matched ..." line for the status, or null when nothing changed.
    /// </summary>
    private string? AutoPickCompanions(string modelPath)
    {
        var info = _imgGen.InspectModel(modelPath);
        if (!info.IsDiffusionOnly || info.Arch is ModelArch.Unknown or ModelArch.UnknownDiffusionOnly) return null;
        var modelName = Path.GetFileName(modelPath);

        var changed = new List<string>();
        void Pick(ComboBox combo, bool needed, HelperSlot slot, string noneItem, string folder)
        {
            var items = combo.Items.Cast<object?>().OfType<string>().Where(i => i != noneItem).ToList();
            var current = combo.SelectedItem as string;
            if (!needed)
            {
                if (current is not null && current != noneItem && combo.Items.Contains(noneItem))
                    combo.SelectedItem = noneItem;   // its handler saves the choice and updates the engine paths
                return;
            }
            int Score(string item) => string.IsNullOrEmpty(folder) ? 0
                : PartDetective.Score(slot, info, modelName, Path.Combine(folder, item));
            int currentScore = current is not null && current != noneItem ? Score(current) : 0;
            var best = items.Select(i => (Item: i, Score: Score(i))).Where(x => x.Score > currentScore)
                            .OrderByDescending(x => x.Score).FirstOrDefault();
            if (best.Item is null || best.Item == current) return;
            combo.SelectedItem = best.Item;
            changed.Add(Path.GetFileNameWithoutExtension(best.Item));
        }

        var te = _settings.TextEncodersFolder;
        Pick(VaeCombo, info.NeedsVae, HelperSlot.Vae, "None (built-in)", _settings.VaeModelsFolder);
        Pick(LlmCombo, info.NeedsLlm, HelperSlot.Llm, "None", te);
        Pick(ClipLCombo, info.NeedsClipL, HelperSlot.ClipL, "None", te);
        Pick(ClipGCombo, info.NeedsClipG, HelperSlot.ClipG, "None", te);
        Pick(T5Combo, info.NeedsT5, HelperSlot.T5, "None", te);
        return changed.Count > 0 ? $"Matched helper files: {string.Join(", ", changed)}." : null;
    }

    // ── What the chosen model needs ─────────────────────────────────────────

    /// <summary>
    /// Fills "What it needs" in the Painting with card: one row per helper file the model needs, with a
    /// tick when the chosen file is the right kind, a cross when it's missing or the wrong kind (naming
    /// what the chosen file really is), and a Get it button when the online helper can fetch it.
    /// A helper file put in the picture models folder by mistake is named as what it is.
    /// </summary>
    private void UpdateModelRequirements()
    {
        if (CheckEngineBtn is not null) CheckEngineBtn.IsVisible = false;
        UpdateEditHint();   // the Describe a Change note depends on the selected model
        UpdatePromptStyleChip();   // and so does what it reads (tags or words)
        ModelReqRows.Children.Clear();
        _needRows = [];
        var folder = _settings.ImageModelsFolder;
        if (string.IsNullOrEmpty(_selectedModelFile) || string.IsNullOrEmpty(folder))
        {
            ModelReqBorder.IsVisible = false;
            return;
        }
        var path = Path.Combine(folder, _selectedModelFile);
        if (!File.Exists(path)) { ModelReqBorder.IsVisible = false; return; }
        ModelReqBorder.IsVisible = true;

        var part = PartDetective.Identify(path);
        if (part.Known && part.Role is not (PartRole.Painter or PartRole.AllInOne))
        {
            ModelReqLabel.Text = $"{part.Sentence} It isn't a picture model, so it can't paint by itself."
                               + (WhereItGoes(part) is { } where ? $" {where}" : "");
            return;
        }

        var info = _imgGen.InspectModel(path);
        var notice = _imgGen.UseEngine ? PictureEngineHost.NoticeFor(info) : null;
        // Families that came after the classic engine's last update: only the built-in picture engine knows them
        var engineNote = info.EngineOnly && !_imgGen.UseEngine
            ? $"Note: {info.FamilyName} needs the built-in picture engine. The classic engine is on in Settings > Pictures, and it doesn't know this kind of model."
            : notice?.Text;
        if (!info.IsDiffusionOnly)
        {
            ModelReqLabel.Text = (info.Arch == ModelArch.HiDreamO1
                    ? $"{info.Label}: ready to use. HiDream-O1 paints in pixels with its own language model inside, so it needs no helper files."
                    : $"{info.Label}: ready to use. The VAE and text encoder are built in.")
                + (info.VPrediction && !_imgGen.UseEngine
                    ? " Note: it's a v-prediction model (like NoobAI v-pred), which only the built-in picture engine can paint with. The classic engine is on in Settings > Pictures, and its pictures would come out grey or burnt."
                    : "")
                + (engineNote is null ? "" : $"\n{engineNote}");
            OfferPictureEngine(notice);
            return;
        }
        // Ideogram 4's second file can't paint by itself: the main file uses it
        if (info.Arch == ModelArch.Ideogram4 && PartDetective.IsIdeogramUncond(_selectedModelFile))
        {
            ModelReqLabel.Text = "This is Ideogram 4's unconditional half. Choose the main Ideogram 4 file instead: TalkBuddy uses this one beside it.";
            return;
        }

        var rows = PartDetective.Rows(info, SlotPath);
        _needRows = rows;
        var lines = new List<string>();
        if (rows.Count == 0)
            lines.Add($"It needs {info.Needs}. Check the model's page for the exact files.");
        else if (rows.All(r => r.State == NeedState.Ready))
            lines.Add("Everything it needs is here.");
        else
            lines.Add($"It needs {string.Join(" and ", rows.Select(r => r.Wants))}.");
        if (ImageRecipes.For(info, _selectedModelFile) is { EditOnly: true })
            lines.Add("Note: this model only edits pictures: use it in the Instruct tab. To paint something new, use Fibo 2.0 Dev.");
        if (engineNote is not null)
            lines.Add(engineNote);
        // GGUF picture models are only experimentally supported by the classic engine.
        else if (_selectedModelFile.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !_imgGen.UseEngine)
            lines.Add("Note: the classic engine's GGUF support is experimental. If it won't load, use the model's .safetensors version, or the built-in picture engine.");
        ModelReqLabel.Text = string.Join("\n", lines);
        RenderNeedRows(rows, Path.GetFileNameWithoutExtension(_selectedModelFile));
        OfferPictureEngine(notice);
    }

    /// <summary>The Picture engine button, only while online features are on. The note itself never names the helper.</summary>
    private void OfferPictureEngine(PictureEngineHost.EngineNotice? notice)
    {
        if (CheckEngineBtn is null) return;
        CheckEngineBtn.IsVisible = notice is not null && CheckPictureEngineRequested is not null && CanGetHelperFiles?.Invoke() == true;
    }

    private void CheckEngineBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (CanGetHelperFiles?.Invoke() != true || CheckPictureEngineRequested is null) return;
        var family = "";
        if (SelectedImageModelPath() is { } path && File.Exists(path)) family = _imgGen.InspectModel(path).FamilyName;
        CheckPictureEngineRequested(family);
        ImgStatus.Text = "The online helper is open on the Picture engine card. Nothing downloads until you press Check for newer there. The next picture uses a new engine.";
    }

    /// <summary>After the helper installs an engine, the note follows the build the next picture will actually run.</summary>
    internal void WatchEngineBuild()
    {
        int build = PictureEngineHost.CurrentBuild();
        if (build == _engineBuildSeen || _busy) return;
        int previous = _engineBuildSeen;
        _engineBuildSeen = build;
        UpdateModelRequirements();
        if (build > previous && previous >= 0)
            ImgStatus.Text = "A newer picture engine is in. The next picture uses it.";
    }

    private string SlotPath(HelperSlot slot) => slot switch
    {
        HelperSlot.Vae => _imgGen.VaePath,
        HelperSlot.Llm => _imgGen.LlmPath,
        HelperSlot.ClipL => _imgGen.ClipLPath,
        HelperSlot.ClipG => _imgGen.ClipGPath,
        HelperSlot.T5 => _imgGen.T5xxlPath,
        HelperSlot.Tokenizer => SelectedImageModelPath() is { } model ? _imgGen.TokenizerPathFor(model) : "",
        HelperSlot.Uncond => SelectedImageModelPath() is { } m ? PartDetective.IdeogramUncondFor(m) ?? "" : "",
        _ => "",
    };

    private static string? WhereItGoes(PartInfo part) => part.Role switch
    {
        PartRole.Vae => "It belongs in your VAE folder (Settings > Pictures), where the VAE list finds it.",
        PartRole.TextEncoder or PartRole.ClipVision => "It belongs in your text encoders folder (Settings > Pictures).",
        PartRole.Style => "It belongs in your LoRA folder (Settings > Pictures).",
        PartRole.VideoPainter => "It belongs in your video models folder, for the Video Studio.",
        _ => null,
    };

    private void RenderNeedRows(IReadOnlyList<NeedRow> rows, string modelName)
    {
        bool canGet = GetHelperFilesRequested is not null && CanGetHelperFiles?.Invoke() == true;
        IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;
        foreach (var row in rows)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*,Auto") };
            var (icon, colour, fallback) = row.State switch
            {
                NeedState.Ready => ("IconCheck", "StatusOk", "#7FC88C"),
                NeedState.Unsure => ("IconInfo", "StatusWait", "#E8B54A"),
                _ => ("IconX", "StatusBad", "#E5735F"),
            };
            var glyph = new HearthIcon
            {
                Data = this.TryFindResource(icon, ActualThemeVariant, out var g) ? g as Geometry : null,
                Size = 13, StrokeWidth = 2.4, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0),
            };
            glyph.SetValue(TextElement.ForegroundProperty, Brush(colour) ?? new SolidColorBrush(Color.Parse(fallback)));
            grid.Children.Add(glyph);

            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(new TextBlock
            {
                Text = $"{row.Label}: {row.Wants}", FontSize = 12, FontWeight = FontWeight.SemiBold,
                Foreground = Brush("TextPrimary"), TextWrapping = TextWrapping.Wrap,
            });
            text.Children.Add(new TextBlock
            {
                Text = row.Detail, FontSize = 11.5, Foreground = Brush("TextMuted"), TextWrapping = TextWrapping.Wrap,
            });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            if (canGet && row.PartId is { } id && row.State is NeedState.Missing or NeedState.Wrong)
            {
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                var down = new HearthIcon { Data = this.TryFindResource("IconDownload", ActualThemeVariant, out var d) ? d as Geometry : null, Size = 12 };
                label.Children.Add(down);
                label.Children.Add(new TextBlock { Text = "Get it", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var get = new Button
                {
                    Content = label, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(10, 4), Tag = id,
                };
                if (this.TryFindResource("HearthPill", ActualThemeVariant, out var pill) && pill is ControlTheme theme) get.Theme = theme;
                ToolTip.SetTip(get, $"Opens the online helper with {row.Wants} ready to download");
                get.Click += (_, _) =>
                {
                    _awaitingHelperFiles = true;
                    GetHelperFilesRequested?.Invoke([id], modelName);
                    ImgStatus.Text = $"The online helper is opening with {row.Wants} ready. Press Download there. "
                                   + "When it's done, come back here and TalkBuddy picks it up by itself.";
                };
                Grid.SetColumn(get, 2);
                grid.Children.Add(get);
            }
            ModelReqRows.Children.Add(grid);
        }
    }

    /// <summary>
    /// After a Get it: when the Lightbox comes back to the front, look in the folders again, choose the
    /// newly downloaded file if it fits, and refresh the rows. Stops looking once nothing is missing.
    /// </summary>
    private void PickUpDownloadedHelperFiles()
    {
        if (!_awaitingHelperFiles || _busy) return;
        ScanAndFillVaeCombo();
        ScanAndFillEncoderCombos();
        var folder = _settings.ImageModelsFolder;
        if (_selectedModelFile is not null && !string.IsNullOrEmpty(folder))
        {
            var modelPath = Path.Combine(folder, _selectedModelFile);
            if (AutoPickCompanions(modelPath) is { } matched) ImgStatus.Text = matched;
        }
        UpdateModelRequirements();
        if (_needRows.All(r => r.State != NeedState.Missing && r.State != NeedState.Wrong) && MissingEditReader() is null) _awaitingHelperFiles = false;
    }

    private void BestForModelBtn_Click(object? sender, RoutedEventArgs e) => ApplyRecommendedSettings(announceUnknown: true);

    /// <summary>Applies the selected model's recipe. Returns false (settings untouched) if there is none.</summary>
    private bool ApplyRecommendedSettings(bool announceUnknown)
    {
        if (_busy) return false;
        var path = SelectedImageModelPath();
        if (path is null || !File.Exists(path))
        {
            if (announceUnknown) ImgStatus.Text = "Pick a model first, then Best settings for this model (in Advanced) sets it up.";
            return false;
        }
        var recipe = ImageRecipes.For(_imgGen.InspectModel(path), Path.GetFileName(path));
        if (recipe is null)
        {
            if (announceUnknown) ImgStatus.Text = "TalkBuddy doesn't know the best settings for this model type yet, so your current settings are kept.";
            return false;
        }

        StepsBox.Text   = recipe.Steps.ToString();
        CfgSlider.Value = recipe.Cfg;
        CfgLabel.Text   = $"{recipe.Cfg:F1}";
        var sampler = SamplerCombo.Items.Cast<string?>()
            .FirstOrDefault(s => string.Equals(s, recipe.Sampler, StringComparison.OrdinalIgnoreCase));
        if (sampler is not null) SamplerCombo.SelectedItem = sampler;
        KarrasCheck.IsChecked = recipe.Karras;

        // Size: keep the current shape, use the family's native long side.
        string size;
        if (_editMode)
        {
            ApplyEditLongSide(recipe.LongSide);
            if (int.TryParse(_createWidth, out var cw) && int.TryParse(_createHeight, out var ch))
            {
                var (w, h) = ImageRecipes.ScaleToLongSide(cw, ch, recipe.LongSide);
                _createWidth = w.ToString(); _createHeight = h.ToString();
            }
            size = $"{WidthBox.Text}×{HeightBox.Text}";
        }
        else
        {
            var cur = (W: int.TryParse(WidthBox.Text, out var w0) ? w0 : 512, H: int.TryParse(HeightBox.Text, out var h0) ? h0 : 512);
            var (w, h) = ImageRecipes.ScaleToLongSide(cur.W, cur.H, recipe.LongSide);
            // Qwen-Image 2.1 and the H3 models take sizes in steps of 32: show the size they really paint
            if (recipe.SizeMultiple > 16) (w, h) = (ImageRecipes.Fit(w, recipe.SizeMultiple), ImageRecipes.Fit(h, recipe.SizeMultiple));
            WidthBox.Text = w.ToString(); HeightBox.Text = h.ToString();
            size = $"{w}×{h}";
        }

        ImgStatus.Text = $"Using {recipe.Family} settings: {size}, {recipe.Steps} steps, CFG {recipe.Cfg:0.#}, "
                       + $"{recipe.Sampler}{(recipe.Karras ? " + Karras" : "")}. You can still change any of them."
                       + (recipe.FixedSteps ? $" It was made to paint in {recipe.Steps} steps: other counts lose its own schedule and come out worse." : "");
        return true;
    }
}

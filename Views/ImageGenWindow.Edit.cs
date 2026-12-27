using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// Edit Photo mode for Image Studio (image-to-image). Kept in its own partial file so the
// main window file doesn't keep growing. Create mode and Edit mode each remember their own
// last result, so flipping between them never throws work away.
public partial class ImageGenWindow
{
    private static readonly string[] EditPhotoExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    private bool    _editMode;
    private string? _editPhotoPath;
    private Bitmap? _editPhotoBitmap;
    private Bitmap? _createBitmap;        // last Create result
    private Bitmap? _editBitmap;          // last Edit result
    private string? _createSavedPath;     // auto-saved copies, reused as the next edit's source
    private string? _editSavedPath;
    private bool    _showingBefore;
    private string? _createWidth, _createHeight; // Create-mode size, restored when leaving Edit mode
    private string  _editTool = "Whole";          // "Whole" (image-to-image) or "Paint" (inpainting)
    private bool    _syncingStrength;             // slider moved by a tool switch, not the user
    private bool    _loadingPhoto;                // a photo is decoding; Apply Edit and new loads wait

    private bool PaintTool => _editTool == "Paint";
    private bool DescribeTool => _editTool == "Describe";
    private bool EnhanceTool => _editTool == "Enhance";
    /// <summary>The Enhance tab is showing: no description, no Advanced sheet, RelayVSR does the work.</summary>
    private bool InEnhanceTab => _editMode && EnhanceTool;
    private string GenerateIdleLabel => !_editMode ? "Develop" : EnhanceTool ? "Enhance" : "Apply edit";

    private const string WholeHint =
        "Describe how the whole picture should look afterwards, for example: \"the same scene at night, moonlight, glowing windows\". Faces and small details can shift a little.";
    private const string DescribeHint =
        "Type the change as an instruction, for example: \"remove the man in the blue shirt\" or \"make it night with glowing lanterns\". "
        + "This needs a model that can edit: FLUX.2 klein and FLUX.3 Klein are small and quick; Qwen-Image 2.1, Qwen-Image-Edit and FLUX Kontext are larger and slower. "
        + "Qwen-Image-Edit works best with a CFG around 2.5 (Advanced); FLUX.2 klein, FLUX.3 Klein and Qwen-Image 2.1 use 1.";
    private const string PaintHint =
        "Paint over what you want to change, then describe what should be there instead. To remove someone, paint over them (and their shadow) and describe the background, for example: \"empty wooden dock, calm water\".";

    private void InitEditPhoto()
    {
        ImageArea.AddHandler(DragDrop.DragOverEvent, ImageArea_DragOver);
        ImageArea.AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false);
        ImageArea.AddHandler(DragDrop.DropEvent, ImageArea_Drop);
        MaskLayer.MaskChanged += UpdateMaskButtons;
    }

    /// <summary>Called from LoadControls while _loading is set.</summary>
    private void LoadEditControls()
    {
        _editTool = _settings.ImageEditTool is "Paint" or "Describe" or "Enhance" ? _settings.ImageEditTool : "Whole";
        BrushSizeSlider.Value     = Math.Clamp(_settings.ImageBrushSize, 4, 80);
        MaskLayer.BrushRadius     = BrushSizeSlider.Value;
        FillMaskedCheck.IsChecked = _settings.ImageInpaintFill;
        ApplyEditToolUi();
        HighlightEditSizeChip();
    }

    // ── Tool: Restyle / Erase / Instruct / Enhance ────────────────────────

    private void EditToolBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string tool }) return;
        SelectEditTool(tool);
    }

    /// <summary>Opens one of the tool tabs ("Whole", "Paint", "Describe" or "Enhance"), leaving Create if needed.</summary>
    private void SelectEditTool(string tool)
    {
        bool wasEditing = _editMode;
        if (!_editMode) SetEditMode(true);   // the Restyle / Erase / Instruct / Enhance tabs are the edit tools
        if (!_editMode || (wasEditing && tool == _editTool)) return;
        _editTool = tool;
        _settings.ImageEditTool = tool;
        _saveSettings();
        ApplyEditToolUi();
        RefreshImageView();
        if (PaintTool && _editPhotoPath is not null)
            ImgStatus.Text = "Paint over the part to change. Right-click (or Eraser) removes paint.";
        else if (DescribeTool)
            ImgStatus.Text = "Type your instruction below, then press Apply edit.";
        else if (EnhanceTool)
            ImgStatus.Text = _editPhotoPath is null
                ? "Choose a picture (or drop one on the frame), then press Enhance."
                : "Choose the size, then press Enhance.";
    }

    private void ApplyEditToolUi()
    {
        CreateModeBtn.Theme       = TabTheme(!_editMode);
        WholePhotoToolBtn.Theme   = TabTheme(_editMode && _editTool == "Whole");
        PaintToolBtn.Theme        = TabTheme(_editMode && PaintTool);
        DescribeToolBtn.Theme     = TabTheme(_editMode && DescribeTool);
        EnhanceToolBtn.Theme      = TabTheme(InEnhanceTab);
        PaintToolsPanel.IsVisible = PaintTool;
        StrengthPanel.IsVisible   = !DescribeTool;   // instruction edits redraw from the photo; no strength
        StrengthTitle.Text        = PaintTool ? "How much to change the painted area" : EnhanceTool ? "How much new detail" : "How much to change";
        // Enhance reads no description: the box, its tools and the Advanced sheet step aside
        PromptBox.IsVisible       = !InEnhanceTab;
        PromptToolsRow.IsVisible  = !InEnhanceTab;
        EnhanceDockNote.IsVisible = InEnhanceTab;
        UpdatePromptStyleChip();
        EnhanceSizePanel.IsVisible = EnhanceTool;
        if (!_busy) GenerateBtn.Content = GenerateIdleLabel;
        UpdateModeVisibility();
        UpdateEditHint();
        // Each tool remembers its own strength: removals need much more freedom than restyles. Enhance's slider is
        // RelayVSR's own "detail", which goes up to all of it.
        _syncingStrength = true;
        EditStrengthSlider.Maximum = EnhanceTool ? 1.0 : 0.95;
        EditStrengthSlider.Value = EnhanceTool ? Math.Clamp(_settings.ImageEnhanceDetail, 0.1, 1.0)
            : Math.Clamp(PaintTool ? _settings.ImageInpaintStrength : _settings.ImageEditStrength, 0.1, 0.95);
        _syncingStrength = false;
        UpdateStrengthLabel();
        RefreshEnhanceSizes();
    }

    private string? SelectedImageModelPath() =>
        string.IsNullOrEmpty(_selectedModelFile) ? null
        : string.IsNullOrEmpty(_settings.ImageModelsFolder) ? _selectedModelFile
        : Path.Combine(_settings.ImageModelsFolder, _selectedModelFile);

    /// <summary>
    /// Classic all-in-one SD/SDXL checkpoints can't take a reference photo, so an instruction
    /// edit would just make an unrelated new picture. Read from the model header, not its name.
    /// </summary>
    private bool SelectedModelCannotFollowInstructions()
    {
        var path = SelectedImageModelPath();
        // All-in-one Kontext/Qwen-Edit checkpoints also classify as AllInOne, so only refuse when the name
        // doesn't say it's an edit model either.
        return path is not null && File.Exists(path) && _imgGen.InspectModel(path).Arch == ModelArch.AllInOne
            && !LooksLikeEditModel(Path.GetFileName(path));
    }

    /// <summary>
    /// FLUX.2, Qwen-Image 2.1, Ideogram 4.6, HiDream-O1 and the H3 picture models edit from a reference picture by
    /// design (the engine's recipes say so), whatever their file name.
    /// </summary>
    private bool SelectedModelEditsNatively()
    {
        var path = SelectedImageModelPath();
        return path is not null && File.Exists(path) && _imgGen.InspectModel(path).Arch is ModelArch.Flux2 or ModelArch.Flux3 or ModelArch.Fibo2
            or ModelArch.QwenImage21 or ModelArch.Ideogram46 or ModelArch.MiniMaxH3Image or ModelArch.PH3Image;
    }

    private static bool LooksLikeEditModel(string name) =>
        name.Contains("edit", StringComparison.OrdinalIgnoreCase) || name.Contains("kontext", StringComparison.OrdinalIgnoreCase);

    /// <summary>Tool hint, plus a model-fit note for Instruct. Also called when the model changes.</summary>
    /// <summary>
    /// Qwen-Image 2.1 and Fibo 2.0 look at the picture they edit through their text encoder's picture reader (the engine's
    /// --llm_vision). With a .gguf encoder that has none beside it, the engine can't edit ("missing reference image
    /// slots", seen live 2026-12-11). Returns the encoder and the reader the online helper could fetch for it (null when
    /// none is known), or null when nothing is missing. A .safetensors encoder carries its own vision parts.
    /// </summary>
    internal (string Encoder, PictureReaders.Reader? Reader)? MissingEditReader()
    {
        var model = SelectedImageModelPath();
        if (model is null || !File.Exists(model) || !_imgGen.UseEngine) return null;
        if (_imgGen.InspectModel(model).Arch is not (ModelArch.QwenImage21 or ModelArch.Fibo2)) return null;
        var encoder = _imgGen.LlmPath;
        if (string.IsNullOrEmpty(encoder) || !encoder.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !File.Exists(encoder)) return null;
        return VisionFiles.FindFor(encoder) is null ? (encoder, PictureReaders.For(encoder)) : null;
    }

    /// <summary>The chosen model's family name ("Qwen-Image 2.1", "Fibo 2.0"...), or "This model".</summary>
    private string SelectedFamilyName() =>
        SelectedImageModelPath() is { } path && File.Exists(path) && _imgGen.InspectModel(path).FamilyName is { Length: > 0 } name ? name : "This model";

    /// <summary>The chosen model is made only to edit (Fibo 2.0 Edit Turbo), so Create can't paint with it.</summary>
    internal bool SelectedModelOnlyEdits() =>
        SelectedImageModelPath() is { } path && File.Exists(path)
        && ImageRecipes.For(_imgGen.InspectModel(path), Path.GetFileName(path)) is { EditOnly: true };

    /// <summary>
    /// HiDream-O1 is said to edit, but the picture engine (up to master-1221, server and command line alike) never hands
    /// it the picture: it paints a new one from the words (tried live 2026-12-11).
    /// </summary>
    internal bool SelectedModelCantEditYet() =>
        SelectedImageModelPath() is { } path && File.Exists(path) && _imgGen.InspectModel(path).Arch == ModelArch.HiDreamO1;

    /// <summary>The chosen model's engine note, or null when this build is fine for it (or the classic engine is on).</summary>
    internal PictureEngineHost.EngineNotice? SelectedEngineNotice()
    {
        var model = SelectedImageModelPath();
        if (model is null || !File.Exists(model) || !_imgGen.UseEngine) return null;
        return PictureEngineHost.NoticeFor(_imgGen.InspectModel(model));
    }

    /// <summary>Why Apply waits: the build is known and too old to edit with this model. An unreadable build does not wait.</summary>
    internal string? EngineTooOldToEdit() =>
        SelectedEngineNotice() is { BlocksEdit: true } note ? note.Text : null;

    private void GetEditReaderBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (MissingEditReader() is not { Reader: { } reader } missing || GetHelperFileBesideRequested is not { } get) return;
        get(reader.Id, $"{SelectedFamilyName()} editing", missing.Encoder);
        _awaitingHelperFiles = true;
        ImgStatus.Text = "The online helper is open with the picture reader filled in. Press Download there; it's saved beside the text encoder.";
    }

    private void UpdateEditHint()
    {
        if (EditHintText is null) return;
        EnhanceFilesPanel.IsVisible = false;
        EditReaderPanel.IsVisible = false;
        if (EditEnginePanel is not null) EditEnginePanel.IsVisible = false;
        if (EnhanceTool) { UpdateEnhanceHint(); return; }
        var hint = DescribeTool ? DescribeHint : PaintTool ? PaintHint : WholeHint;
        if (DescribeTool && _selectedModelFile is { } name)
        {
            if (SelectedModelCantEditYet())
                hint += "\n\nHiDream-O1 can't edit a picture with the picture engine yet: it would paint a new picture from your words instead. "
                      + "For an edit, pick Qwen-Image 2.1, FLUX.2 or another edit model.";
            else if (SelectedModelCannotFollowInstructions())
                hint += $"\n\n{name} is a classic SD/SDXL model and can't follow edit instructions. Use Restyle or Erase with it, or pick an edit model.";
            else if (!LooksLikeEditModel(name) && !SelectedModelEditsNatively())
                hint += $"\n\nNote: {name} doesn't look like an edit model (they usually have \"edit\" or \"kontext\" in the name, or are FLUX.2, FLUX.3, Fibo 2.0, Qwen-Image 2.1 or Ideogram 4.6). It may ignore your instruction.";
            else if (SelectedEngineNotice() is { } engineNote)
            {
                hint += "\n\n" + engineNote.Text;
                if (EditEnginePanel is not null && CheckPictureEngineRequested is not null && CanGetHelperFiles?.Invoke() == true)
                    EditEnginePanel.IsVisible = true;
            }
            else if (MissingEditReader() is { } missing)
            {
                hint += $"\n\nTo edit, {SelectedFamilyName()} also looks at your picture through its text encoder's picture reader: an \"mmproj\" file "
                      + $"beside {Path.GetFileName(missing.Encoder)}, which isn't there yet. "
                      + (missing.Reader is { } r
                          ? $"It's the one made for {r.MadeFor} ({r.SizeText})."
                          : "Get it from the page you got the text encoder from, and put it in the same folder.");
                if (missing.Reader is { } reader && GetHelperFileBesideRequested is not null && CanGetHelperFiles?.Invoke() == true)
                {
                    GetEditReaderBtn.Content = $"Get the picture reader ({reader.SizeText})";
                    EditReaderPanel.IsVisible = true;
                }
            }
        }
        EditHintText.Text = hint;
    }

    private void BrushSizeSlider_ValueChanged(object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (BrushSizeLabel is null || MaskLayer is null) return;
        var size = (int)Math.Round(BrushSizeSlider.Value);
        BrushSizeLabel.Text   = size.ToString();
        MaskLayer.BrushRadius = size;
        if (!_loading) _settings.ImageBrushSize = size;
    }

    private void EraserBtn_Click(object? sender, RoutedEventArgs e)
    {
        MaskLayer.EraseMode = !MaskLayer.EraseMode;
        EraserBtn.Theme = ButtonTheme(MaskLayer.EraseMode);
        EraserBtn.Content = MaskLayer.EraseMode ? "Erasing" : "Eraser";
    }

    private void UndoMaskBtn_Click(object? sender, RoutedEventArgs e) => MaskLayer.Undo();
    private void ClearMaskBtn_Click(object? sender, RoutedEventArgs e) => MaskLayer.Clear();

    private void FillMaskedCheck_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (!_loading) _settings.ImageInpaintFill = FillMaskedCheck.IsChecked == true;
    }

    private void UpdateMaskButtons()
    {
        // MaskLayer.IsEnabled is the lock flag (SetEditControlsLocked runs before _busy clears).
        UndoMaskBtn.IsEnabled  = MaskLayer.IsEnabled && MaskLayer.CanUndo;
        ClearMaskBtn.IsEnabled = MaskLayer.IsEnabled && MaskLayer.HasMask;
    }

    // ── Mode switch ───────────────────────────────────────────────────────

    private void CreateModeBtn_Click(object? sender, RoutedEventArgs e) => SetEditMode(false);
    private void EditModeBtn_Click(object? sender, RoutedEventArgs e) => SetEditMode(true);

    private void SetEditMode(bool on)
    {
        if (_busy || _editMode == on) return;
        _editMode = on;

        if (on)
        {
            _createWidth  = WidthBox.Text;
            _createHeight = HeightBox.Text;
            FitSizeToPhoto();
        }
        else
        {
            if (_createWidth  is not null) WidthBox.Text  = _createWidth;
            if (_createHeight is not null) HeightBox.Text = _createHeight;
        }

        ApplyEditToolUi();
        EditPanel.IsVisible     = on;
        EditSizePanel.IsVisible = on;
        AspectPanel.IsVisible   = !on;
        GenerateBtn.Content     = GenerateIdleLabel;

        _lastBitmap           = on ? _editBitmap : _createBitmap;
        SaveBtn.IsVisible     = _lastBitmap != null;
        LastSeedLabel.IsVisible = false;
        ImgStatus.Text = !on ? ""
            : EnhanceTool
                ? _editPhotoPath is null ? "Choose a picture (or drop one on the frame), then press Enhance." : "Choose the size, then press Enhance."
            : _editPhotoPath is null
                ? "Choose a photo (or drop one on the frame), describe how it should look, then press Apply edit."
                : "Describe the change, then press Apply edit.";
        RefreshImageView();
    }

    private static ControlTheme ButtonTheme(bool on) =>
        (ControlTheme)Application.Current!.Resources[on ? "HearthChipOn" : "HearthPill"]!;

    private static ControlTheme TabTheme(bool on) =>
        (ControlTheme)Application.Current!.Resources[on ? "HearthTabOn" : "HearthTab"]!;

    // ── Choosing the photo ────────────────────────────────────────────────

    private async void PickEditPhotoBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a photo to edit",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Pictures") { Patterns = EditPhotoExtensions.Select(x => "*" + x).ToArray() },
                new FilePickerFileType("All files") { Patterns = ["*.*"] }
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await LoadEditPhotoAsync(path);
    }

    private void ClearEditPhotoBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _loadingPhoto) return;
        var oldPhoto = _editPhotoBitmap;
        var oldEdit  = _editBitmap;
        _editPhotoPath   = null;
        _editPhotoBitmap = null;
        _editBitmap      = null;
        _editSavedPath   = null;
        _showingBefore   = false;
        MaskLayer.Reset(0, 0);
        if (_editMode) { _lastBitmap = null; SaveBtn.IsVisible = false; LastSeedLabel.IsVisible = false; }
        EditPhotoLabel.Text = "No photo yet. Choose one, or drag it onto the picture area.";
        ClearEditPhotoBtn.IsVisible = false;
        ImgStatus.Text = "";
        RefreshImageView();
        ReleaseUnused(oldPhoto);
        ReleaseUnused(oldEdit);
    }

    private static bool IsEditablePhoto(string path) =>
        EditPhotoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Makes <paramref name="path"/> the photo being edited. Returns false if it can't be used.</summary>
    internal async Task<bool> LoadEditPhotoAsync(string path)
    {
        if (_busy || _loadingPhoto) return false;
        if (!IsEditablePhoto(path))
        {
            ImgStatus.Text = "That file isn't a picture TalkBuddy can edit. Use a PNG, JPG, WEBP or BMP image.";
            return false;
        }

        var size = ImageGenService.ReadImageSize(path);
        Bitmap? display = null;
        if (size is { } s)
        {
            // While decoding, Apply Edit must not start (and a second load must not overlap):
            // otherwise the photo and mask could change underneath a running edit.
            _loadingPhoto = true;
            ImgStatus.Text = "Opening photo…";
            try
            {
                // Decode a screen-sized copy for display; the full-size file is read again at generate time.
                // Decoded upright (EXIF rotation applied), so it matches the size, mask and result.
                display = await Task.Run(() =>
                {
                    using var upright = ImageGenService.DecodeOriented(path)
                        ?? throw new InvalidDataException("unreadable image");
                    using var small = upright.Width > 1600
                        ? upright.Resize(new SkiaSharp.SKImageInfo(1600, Math.Max(1, (int)Math.Round(upright.Height * 1600.0 / upright.Width))), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear))
                        : null;
                    using var data = (small ?? upright).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                    return new Bitmap(new MemoryStream(data.ToArray()));
                });
            }
            catch { display = null; }
            finally { _loadingPhoto = false; }
        }
        if (size is null || display is null)
        {
            ImgStatus.Text = "Couldn't open that picture. It may be damaged or in a format TalkBuddy can't read.";
            return false;
        }
        if (_busy || IsClosed)
        {
            // Defensive: something started while decoding. Keep the current photo.
            display.Dispose();
            return false;
        }

        if (!_editMode) SetEditMode(true);
        var oldPhoto = _editPhotoBitmap;
        var oldEdit  = _editBitmap;
        _editPhotoPath   = path;
        _editPhotoBitmap = display;
        _editBitmap      = null;   // a new starting photo makes the old result stale
        _editSavedPath   = null;
        _showingBefore   = false;
        _lastBitmap      = null;
        SaveBtn.IsVisible       = false;
        LastSeedLabel.IsVisible = false;

        EditPhotoLabel.Text = $"{Path.GetFileName(path)}  ·  {size.Value.Width}×{size.Value.Height}";
        ToolTip.SetTip(EditPhotoLabel, path);
        ClearEditPhotoBtn.IsVisible = true;
        MaskLayer.Reset(size.Value.Width, size.Value.Height);   // a new photo always starts unpainted
        FitSizeToPhoto();
        RefreshEnhanceSizes();
        ImgStatus.Text = PaintTool ? "Photo ready. Paint over the part to change, describe it, then press Apply edit."
            : EnhanceTool ? "Picture ready. Choose the size, then press Enhance."
            : "Photo ready. Describe how it should look, then press Apply edit.";
        RefreshImageView();
        ReleaseUnused(oldPhoto);
        ReleaseUnused(oldEdit);
        return true;
    }

    /// <summary>
    /// Frees a replaced bitmap once nothing in the window still uses it (photos can be large and
    /// chaining edits would otherwise pile them up). Deferred so the screen has moved on first.
    /// </summary>
    private void ReleaseUnused(Bitmap? old)
    {
        if (old is null) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(old, _editPhotoBitmap) || ReferenceEquals(old, _editBitmap)
                || ReferenceEquals(old, _createBitmap) || ReferenceEquals(old, _lastBitmap)) return;
            old.Dispose();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    // ── Drag and drop onto the picture area ───────────────────────────────

    private void ImageArea_DragOver(object? sender, DragEventArgs e)
    {
        var ok = !_busy && DroppedPhotoPath(e) is not null;
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.IsVisible = ok;
        e.Handled = true;
    }

    private async void ImageArea_Drop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        DropHint.IsVisible = false;
        if (_busy) return;
        var path = DroppedPhotoPath(e);
        if (path is null)
        {
            ImgStatus.Text = "Drop a picture file (PNG, JPG, WEBP or BMP) to edit it.";
            return;
        }
        await LoadEditPhotoAsync(path);
    }

    private static string? DroppedPhotoPath(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault(IsEditablePhoto);

    // ── Strength + size ───────────────────────────────────────────────────

    private void EditStrengthSlider_ValueChanged(object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (EditStrengthLabel is null) return;
        UpdateStrengthLabel();
        if (_loading || _syncingStrength) return;
        var v = Math.Round(EditStrengthSlider.Value, 2);
        if (EnhanceTool) _settings.ImageEnhanceDetail = v;
        else if (PaintTool) _settings.ImageInpaintStrength = v;
        else _settings.ImageEditStrength = v;
    }

    private void UpdateStrengthLabel()
    {
        var v = EditStrengthSlider.Value;
        var word = EnhanceTool ? v switch { < 0.35 => "Gentle", < 0.7 => "Medium", < 0.95 => "Strong", _ => "Full" } : v switch
        {
            < 0.3  => "Subtle",
            < 0.5  => "Light",
            < 0.7  => "Medium",
            < 0.9  => "Strong",
            _      => "Reimagine",
        };
        EditStrengthLabel.Text = $"{word} · {Math.Round(v * 100)}%";
    }

    private void EditSizeBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var longSide)) return;
        ApplyEditLongSide(longSide);
    }

    private void ApplyEditLongSide(int longSide)
    {
        _settings.ImageEditLongSide = longSide;
        _saveSettings();
        FitSizeToPhoto();
        HighlightEditSizeChip();
    }

    private void FitSizeToPhoto()
    {
        if (_editPhotoPath is null || ImageGenService.ReadImageSize(_editPhotoPath) is not { } src) return;
        var (w, h) = ImageGenService.FitEditSize(src.Width, src.Height, _settings.ImageEditLongSide);
        WidthBox.Text  = w.ToString();
        HeightBox.Text = h.ToString();
    }

    private void HighlightEditSizeChip()
    {
        foreach (var chip in new[] { EditSize512Btn, EditSize768Btn, EditSize1024Btn })
            chip.Theme = ButtonTheme(chip.Tag as string == _settings.ImageEditLongSide.ToString());
    }

    // ── Before / After + chaining edits ───────────────────────────────────

    private void CompareBtn_Click(object? sender, RoutedEventArgs e)
    {
        _showingBefore = !_showingBefore;
        RefreshImageView();
    }

    private async void KeepEditingBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _editBitmap is null) return;
        var path = EnsureResultFile(_editBitmap, _editSavedPath);
        if (path is null) { ImgStatus.Text = "Couldn't prepare the result for another edit."; return; }
        if (await LoadEditPhotoAsync(path))
            ImgStatus.Text = "Your result is now the starting photo. Describe the next change.";
    }

    private async void EditCreatedBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _createBitmap is null) return;
        var path = EnsureResultFile(_createBitmap, _createSavedPath);
        if (path is null) { ImgStatus.Text = "Couldn't prepare this image for editing."; return; }
        await LoadEditPhotoAsync(path);
    }

    /// <summary>Returns a file holding <paramref name="bmp"/>: its auto-saved copy if that still exists, otherwise a temp PNG.</summary>
    private static string? EnsureResultFile(Bitmap bmp, string? savedPath)
    {
        if (savedPath is not null && File.Exists(savedPath)) return savedPath;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "TalkBuddy", "PhotoEdits");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"edit_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..8]}.png");
            using var fs = File.Create(path);
            bmp.Save(fs, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return path;
        }
        catch { return null; }
    }

    // ── The picture area ──────────────────────────────────────────────────

    /// <summary>Single place that decides what the right-hand picture area shows.</summary>
    private void RefreshImageView()
    {
        var hasPhoto = _editMode && _editPhotoBitmap is not null;

        if (_busy)
        {
            // While working: in Edit mode show the original, dimmed; otherwise the placeholder.
            ResultImage.IsVisible      = false;
            SourceImage.Source         = _editPhotoBitmap;
            SourceImage.IsVisible      = hasPhoto;
            SourceImage.Opacity        = hasPhoto ? 0.45 : 0;
            ImagePlaceholder.IsVisible = !hasPhoto;
            ImagePlaceholder.Text      = InEnhanceTab ? "Enhancing your picture…" : _editMode ? "Editing your photo…" : "Your picture will appear here";
            BeforeAfterBadge.IsVisible = false;
            ResultActionBar.IsVisible  = false;
            MaskLayer.IsVisible        = false;
            return;
        }

        var result = _editMode ? _editBitmap : _createBitmap;
        var hasResult = result is not null;
        ResultImage.Source = result;
        _lastBitmap        = result;      // what Save writes is always what's on screen
        SaveBtn.IsVisible  = hasResult;
        ShowInFolderBtn.IsVisible = SavedFileOf(result) is not null;

        if (_editMode)
        {
            var showBefore = hasPhoto && (!hasResult || _showingBefore);
            SourceImage.Source    = _editPhotoBitmap;
            SourceImage.IsVisible = hasPhoto;
            SourceImage.Opacity   = showBefore ? 1 : 0;
            ResultImage.IsVisible = hasResult;
            ResultImage.Opacity   = showBefore ? 0 : 1;
            ImagePlaceholder.IsVisible = !hasPhoto && !hasResult;
            ImagePlaceholder.Text = "Drop a photo here, or press Choose photo.\n\nSnapshots, screenshots and photos all work.";
            BeforeAfterBadge.IsVisible = hasPhoto && hasResult;
            BeforeAfterText.Text       = showBefore ? "BEFORE" : "AFTER";
            ResultActionBar.IsVisible  = hasResult;
            CompareBtn.IsVisible       = hasPhoto && hasResult;
            CompareBtn.Content         = _showingBefore ? "Show after" : "Show before";
            KeepEditingBtn.IsVisible   = hasResult;
            EditCreatedBtn.IsVisible   = false;
            BringToLifeBtn.IsVisible   = hasResult;
            MakeBiggerBtn.IsVisible    = hasResult;
            // The brush layer only makes sense over the original; showing "Before" lets you refine it.
            MaskLayer.IsVisible        = PaintTool && hasPhoto && showBefore;
        }
        else
        {
            SourceImage.IsVisible      = false;
            ResultImage.IsVisible      = hasResult;
            ResultImage.Opacity        = 1;
            ImagePlaceholder.IsVisible = !hasResult;
            ImagePlaceholder.Text      = "Your picture will appear here";
            BeforeAfterBadge.IsVisible = false;
            ResultActionBar.IsVisible  = hasResult;
            CompareBtn.IsVisible       = false;
            KeepEditingBtn.IsVisible   = false;
            EditCreatedBtn.IsVisible   = hasResult;
            BringToLifeBtn.IsVisible   = hasResult;
            MakeBiggerBtn.IsVisible    = hasResult;
            MaskLayer.IsVisible        = false;
        }
    }

    private void SetEditControlsLocked(bool locked)
    {
        CreateModeBtn.IsEnabled     = !locked;
        EditModeBtn.IsEnabled       = !locked;
        PickEditPhotoBtn.IsEnabled  = !locked;
        ClearEditPhotoBtn.IsEnabled = !locked;
        KeepEditingBtn.IsEnabled    = !locked;
        EditCreatedBtn.IsEnabled    = !locked;
        BringToLifeBtn.IsEnabled    = !locked;
        MakeBiggerBtn.IsEnabled     = !locked;
        WholePhotoToolBtn.IsEnabled = !locked;
        PaintToolBtn.IsEnabled      = !locked;
        DescribeToolBtn.IsEnabled   = !locked;
        EnhanceToolBtn.IsEnabled    = !locked;
        EnhanceSizePanel.IsEnabled  = !locked;
        EnhanceFilesPanel.IsEnabled = !locked;
        BrushSizeSlider.IsEnabled   = !locked;
        EraserBtn.IsEnabled         = !locked;
        FillMaskedCheck.IsEnabled   = !locked;
        MaskLayer.IsEnabled         = !locked;
        UpdateMaskButtons();
    }
}

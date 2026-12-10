using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Enhance tab: RelayVSR (PictureEnhancer) makes a picture bigger and paints in real new detail. It is one of the
// tool tabs, so it shares their photo picker, drop on the frame, Before/After and "Keep editing"; the description box
// steps aside (RelayVSR reads none) and Develop becomes Enhance (Stop while it works). Make it bigger's menu brings the
// picture on the print here too ("with new detail"), so Show before can show what was added.
public partial class ImageGenWindow
{
    private const string EnhanceHint =
        "Enhance makes a picture bigger and paints in real new detail: fur, hair, skin, leaves, fabric. There's nothing to type. "
        + "It can change small things a little (eyes, lettering), so compare with Show before. \"How much new detail\" goes from gentle to all it can add.";

    /// <summary>Done when the last Enhance has finished (the checks wait on it).</summary>
    internal Task EnhanceDone { get; private set; } = Task.CompletedTask;

    private void StartEnhance() => EnhanceDone = EnhanceCoreAsync();

    private void InitEnhance()
    {
        // Back from the online helper (or Explorer): the files may have arrived
        Activated += (_, _) =>
        {
            if (!InEnhanceTab || _busy) return;
            UpdateEditHint();
            RefreshEnhanceSizes();
        };
    }

    /// <summary>The size to make: the one chosen, when the files can make it.</summary>
    private int EnhanceFactor(PictureEnhancer.Pair? pair)
    {
        int factor = _settings.ImageEnhanceFactor == 4 ? 4 : 2;
        return pair is null || PictureEnhancer.Factors(pair).Contains(factor) ? factor : 2;
    }

    /// <summary>The size chips: what each makes of the picture in the tab, the chosen one lit, one that would be too big dimmed.</summary>
    private void RefreshEnhanceSizes()
    {
        if (EnhanceSizePanel is null || !EnhanceTool) return;
        var pair = PictureEnhancer.Find(_settings);
        var size = _editPhotoPath is null ? null : ImageGenService.ReadImageSize(_editPhotoPath);
        int chosen = EnhanceFactor(pair);
        foreach (var (chip, factor, words) in new[] { (EnhanceTwiceBtn, 2, "Twice as big"), (EnhanceFourBtn, 4, "Four times as big") })
        {
            chip.IsVisible = pair is null || PictureEnhancer.Factors(pair).Contains(factor);
            chip.Content = size is { } s ? $"{words}  ·  {s.Width * factor} × {s.Height * factor}" : words;
            chip.Theme = ButtonTheme(factor == chosen);
            bool fits = size is not { } t || PictureEnhancer.Fits(t.Width, t.Height, factor);
            chip.Opacity = fits ? 1 : 0.5;
            ToolTip.SetTip(chip, fits ? null : $"Too big: Enhance makes pictures up to {PictureEnhancer.LargestResult} px across.");
        }
    }

    private void EnhanceSizeBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string tag } || !int.TryParse(tag, out var factor)) return;
        _settings.ImageEnhanceFactor = factor;
        _saveSettings();
        RefreshEnhanceSizes();
    }

    /// <summary>The Enhance tab's hint: what it does, how big, and what it still needs (RelayVSR, the picture engine).</summary>
    private void UpdateEnhanceHint()
    {
        var pair = PictureEnhancer.Find(_settings);
        var text = EnhanceHint + (pair?.Scale == 2
            ? $" Pictures up to {PictureEnhancer.LargestResult / 2} px across can be made twice as big."
            : $" Pictures up to {PictureEnhancer.LargestResult / 4} px across can be made four times as big, up to {PictureEnhancer.LargestResult / 2} px twice.");
        if (pair is null)
        {
            var folder = PictureUpscaler.Folder(_settings);
            var half = PictureEnhancer.MissingHalf(_settings);
            text += half.Length > 0
                ? $"\n\nRelayVSR is missing {half}. Both files go in {folder}."
                : $"\n\nEnhance needs RelayVSR: two files, {PictureEnhancer.DownloadSize} together (free, Apache-2.0 licence). They go in {folder}.";
            EnhanceGetBtn.IsVisible = GetHelperFilesRequested is not null && CanGetHelperFiles?.Invoke() == true;
            EnhanceFilesPanel.IsVisible = true;
        }
        else if (PictureEnhancer.WhyCantRun() is { } why) text += "\n\n" + why;
        EditHintText.Text = text;
    }

    private void EnhanceGetBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (GetHelperFilesRequested is not { } get) return;
        get(PictureEnhancer.DownloadIds, "Enhance");
        ImgStatus.Text = "The online helper is opening with both files filled in. Press Download in each; Enhance is ready when you come back.";
    }

    private void EnhanceFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        var folder = PictureUpscaler.Folder(_settings);
        ImgStatus.Text = FileLocation.Open(folder) is { } why
            ? $"Couldn't open {folder}: {why}"
            : "Put both RelayVSR files in this folder (the model and its flash VAE), then come back to the Lightbox.";
    }

    private async Task EnhanceCoreAsync()
    {
        if (_busy || _enlarging) return;
        var photo = _editPhotoPath;
        if (photo is null || !File.Exists(photo)) { ImgStatus.Text = "Choose a picture first: press Choose photo, or drag one onto the frame."; return; }
        if (_chatBusy() || _enhancing || _reloadingChat) { ImgStatus.Text = "Wait for the current reply to finish or stop it, then press Enhance."; return; }
        if (OtherGpuWork?.Invoke() is { } other) { ImgStatus.Text = other; return; }
        var pair = PictureEnhancer.Find(_settings);
        if (pair is null)
        {
            UpdateEditHint();
            ImgStatus.Text = "Enhance needs RelayVSR first: see the note above.";
            return;
        }
        if (PictureEnhancer.WhyCantRun() is { } why) { ImgStatus.Text = why; return; }
        if (ImageGenService.ReadImageSize(photo) is not { } size) { ImgStatus.Text = "Couldn't read that picture."; return; }
        int factor = EnhanceFactor(pair);
        if (!PictureEnhancer.Fits(size.Width, size.Height, factor)) { ImgStatus.Text = PictureEnhancer.TooBig(size.Width, size.Height, factor); return; }
        string target;
        try { target = BiggerPath(photo, factor, "enhanced"); }
        catch (Exception ex) { ImgStatus.Text = "Couldn't enhance it: " + ex.Message; return; }
        var recipe = ReadRecipe(photo);
        var detail = _settings.ImageEnhanceDetail;
        try { _saveSettings(); } catch { }   // the slider's detail and the size are kept for next time

        _busy = true;
        InferenceStateChanged?.Invoke();
        _generateCts = new CancellationTokenSource();
        var ct = _generateCts.Token;
        SetControlsLocked(true);
        GenerateBtn.Content = "Stop";
        RefreshImageView();
        SaveBtn.IsVisible = false;
        LastSeedLabel.IsVisible = false;
        TimeRemainingLabel.IsVisible = false;
        GenProgressBar.Value = 0;
        GenProgressBar.IsVisible = true;
        ImgStatus.Text = "Getting the picture ready…";
        var replaced = _editBitmap;
        bool made = false;
        var clock = Stopwatch.StartNew();
        try
        {
            // RelayVSR needs most of a graphics card: the Lightbox's picture model makes room first, and the chat model
            // rests when the two don't fit together (Settings > Pictures). It comes back when the Lightbox closes.
            _imgGen.ReleaseEngine();
            var (inW, inH) = PictureEnhancer.InputSize(size.Width, size.Height, pair.Scale);
            await PauseChatIfNeededAsync(PictureEnhancer.NeedBytes(inW * pair.Scale, inH * pair.Scale));
            var progress = new Progress<(double Fraction, string Stage)>(p =>
            {
                if (!_busy) return;
                GenProgressBar.Value = p.Fraction * 100;
                ImgStatus.Text = p.Stage;
            });
            var (w, h) = await PictureEnhancer.EnhanceAsync(photo, pair, factor, detail, target, progress, ct);
            if (recipe is not null)
                WriteRecipe(target, recipe with { Width = w, Height = h, Mode = $"Enhanced {factor}x", Created = DateTime.Now });
            var shown = await Task.Run(() => { using var fs = File.OpenRead(target); return new Bitmap(fs); });
            if (IsClosed) { shown.Dispose(); return; }
            _editBitmap = shown;
            _editSavedPath = target;
            _showingBefore = false;
            made = true;
            var secs = clock.Elapsed.TotalSeconds;
            ImgStatus.Text = $"Enhanced: {w} × {h}, in {(secs < 90 ? $"{secs:0} seconds" : $"{secs / 60:0.#} minutes")}. "
                             + "Press Show before to see what it added. It's in your album.";
        }
        catch (OperationCanceledException) { if (!IsClosed) ImgStatus.Text = "Stopped. The picture wasn't enhanced."; }
        catch (Exception ex) { if (!IsClosed) ImgStatus.Text = "Couldn't enhance it: " + ex.Message; }
        finally
        {
            ShowChatResting();
            SetControlsLocked(false);
            _busy = false;
            RefreshChatAvailability();
            InferenceStateChanged?.Invoke();
            _generateCts?.Dispose();
            _generateCts = null;
            GenerateBtn.Content = GenerateIdleLabel;
            GenProgressBar.IsVisible = false;
            if (!IsClosed)
            {
                RefreshImageView();
                if (made) { ReleaseUnused(replaced); RefreshAlbum(); }
            }
            if (_pendingDispose && _ownsImgGen) { _pendingDispose = false; _imgGen.Dispose(); }
        }
    }

    /// <summary>
    /// Make it bigger's "with new detail": the picture on the print opens in the Enhance tab (so Show before shows what
    /// RelayVSR added) and, given a size, is enhanced. Without a size the tab says what it needs.
    /// </summary>
    internal async Task EnhanceShownPictureAsync(int? factor)
    {
        if (_busy || _enlarging) { ImgStatus.Text = "The Lightbox is busy. Enhance when it's done."; return; }
        string source;
        try { source = ShownPicturePath("picture.png"); }
        catch (Exception ex) { ImgStatus.Text = "Couldn't enhance it: " + ex.Message; return; }
        if (!await LoadEditPhotoAsync(source)) return;
        SelectEditTool("Enhance");
        if (factor is not { } f) return;
        _settings.ImageEnhanceFactor = f;
        RefreshEnhanceSizes();
        StartEnhance();
        await EnhanceDone;
    }
}

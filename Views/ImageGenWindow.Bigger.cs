using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// "Make it bigger" under a finished picture: an ESRGAN upscaler (PictureUpscaler) makes a copy twice or four times as
// big with sharp detail. The copy is a new picture in the album, shown on the print when it's done. Without an
// upscaler file the button's menu offers to get one (the online helper) or opens the folder it goes in.
public partial class ImageGenWindow
{
    private bool _enlarging;
    private CancellationTokenSource? _biggerCts;
    private int? _pendingBigger;   // the Album asked before the Lightbox had opened
    private bool _pendingEnhance;  // the same, for the Album's Enhance

    /// <summary>The album file a picture on the print was saved as; null when it was never saved, or has gone since.</summary>
    private string? SavedFileOf(Avalonia.Media.Imaging.Bitmap? shown)
    {
        if (shown is null) return null;
        if (ReferenceEquals(shown, _createBitmap) && _createSavedPath is { } saved && File.Exists(saved)) return saved;
        if (ReferenceEquals(shown, _editBitmap) && _editSavedPath is { } edited && File.Exists(edited)) return edited;
        return null;
    }

    /// <summary>The file of the picture on the print: its album file when it has one, else a copy in TalkBuddy's temp folder.</summary>
    private string ShownPicturePath(string copyName)
    {
        if (_lastBitmap is null) throw new InvalidOperationException("there's no picture on the print.");
        if (SavedFileOf(_lastBitmap) is { } saved) return saved;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Temp");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, copyName);
        _lastBitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return path;
    }

    private void MakeBiggerBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_enlarging) { _biggerCts?.Cancel(); return; }
        ShowBiggerMenu();
    }

    /// <summary>The choices under "Make it bigger" (the checks read them).</summary>
    internal MenuFlyout BiggerMenu()
    {
        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.TopEdgeAlignedLeft };
        void Add(string text, Action act, string? name = null)
        {
            var item = new MenuItem { Header = text };
            if (name is not null) item.Name = name;
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        void Note(string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false });

        var upscaler = PictureUpscaler.Pick(_settings);
        var size = _lastBitmap?.PixelSize;
        if (upscaler is null)
        {
            Note("Making a picture bigger needs an upscaler file (Real-ESRGAN, about 70 MB).");
            if (GetHelperFilesRequested is not null && CanGetHelperFiles?.Invoke() == true)
                Add("Get the upscaler", () => GetHelperFilesRequested([PictureUpscaler.DownloadId], "Make it bigger"), "GetUpscalerItem");
            else
                Add("Open the upscaler folder (put an ESRGAN file in it)", OpenUpscalerFolder, "OpenUpscalerFolderItem");
        }
        else if (size is not { } s || !PictureUpscaler.Fits(s.Width, s.Height))
        {
            Note(size is { } t
                ? $"This picture is already big ({t.Width} × {t.Height}). Pictures up to {PictureUpscaler.LargestSource} px across can be made bigger."
                : "There's no picture to make bigger yet.");
        }
        else
        {
            Add($"Twice as big  ·  {s.Width * 2} × {s.Height * 2}", () => _ = MakeBiggerAsync(2), "TwiceAsBigItem");
            Add($"Four times as big  ·  {s.Width * 4} × {s.Height * 4}", () => _ = MakeBiggerAsync(4), "FourTimesAsBigItem");
            var all = PictureUpscaler.Find(_settings);
            if (all.Count > 1)
            {
                menu.Items.Add(new Separator());
                foreach (var file in all)
                {
                    var name = Path.GetFileName(file);
                    var item = new MenuItem
                    {
                        Header = name.Replace("_", "__"),   // a single "_" would be taken as a keyboard shortcut and vanish
                        ToggleType = MenuItemToggleType.Radio,
                        IsChecked = string.Equals(file, upscaler, StringComparison.OrdinalIgnoreCase),
                    };
                    item.Click += (_, _) => { _settings.LastUpscalerName = name; _saveSettings(); };
                    menu.Items.Add(item);
                }
            }
        }

        // Enhance: bigger with real new detail (RelayVSR), in the Enhance tab so Show before can show what it added
        if (size is { } z && PictureEnhancer.Fits(z.Width, z.Height, 2))
        {
            menu.Items.Add(new Separator());
            if (PictureEnhancer.Find(_settings) is not { } pair)
                Add("With new detail too: Enhance…", () => _ = EnhanceShownPictureAsync(null), "EnhanceTabItem");
            else
                foreach (var f in PictureEnhancer.Factors(pair).Where(f => PictureEnhancer.Fits(z.Width, z.Height, f)))
                    Add($"{(f == 2 ? "Twice" : "Four times")} as big, with new detail  ·  {z.Width * f} × {z.Height * f}",
                        () => _ = EnhanceShownPictureAsync(f), f == 2 ? "EnhanceTwiceItem" : "EnhanceFourItem");
        }
        return menu;
    }

    private void ShowBiggerMenu()
    {
        if (!MakeBiggerBtn.IsVisible) return;
        BiggerMenu().ShowAt(MakeBiggerBtn);
    }

    private void OpenUpscalerFolder()
    {
        var folder = PictureUpscaler.Folder(_settings);
        ImgStatus.Text = FileLocation.Open(folder) is { } why
            ? $"Couldn't open {folder}: {why}"
            : "Put an ESRGAN upscaler (.safetensors or .pth) in this folder, such as Real-ESRGAN x4plus. Then press Make it bigger again.";
    }

    /// <summary>
    /// The Album's "Make it bigger": the picture on the print, then made bigger (waits for the Lightbox to open).
    /// Without an upscaler, the button's menu opens so it can be fetched.
    /// </summary>
    public void MakeBiggerFromAlbum(string path, int factor)
    {
        if (!_openedOnce) { _pendingAlbumPicture = path; _pendingBigger = factor; return; }
        if (_busy || _enlarging) { ImgStatus.Text = "The Lightbox is busy. Make it bigger when it's done."; return; }
        ShowAlbumPicture(path);
        if (!ReferenceEquals(_lastBitmap, _createBitmap) || _createSavedPath != path) return;   // it didn't open
        if (PictureUpscaler.Pick(_settings) is null)
        {
            // After layout, so the menu has a button to sit on
            Dispatcher.UIThread.Post(ShowBiggerMenu, DispatcherPriority.Background);
            return;
        }
        _ = MakeBiggerAsync(factor);
    }

    /// <summary>
    /// The Album's "Enhance in the Lightbox": the picture on the print, then in the Enhance tab with its sizes and
    /// detail (or what Enhance still needs). Waits for the Lightbox to open.
    /// </summary>
    public void EnhanceFromAlbum(string path)
    {
        if (!_openedOnce) { _pendingAlbumPicture = path; _pendingEnhance = true; return; }
        if (_busy || _enlarging) { ImgStatus.Text = "The Lightbox is busy. Enhance when it's done."; return; }
        ShowAlbumPicture(path);
        if (!ReferenceEquals(_lastBitmap, _createBitmap) || _createSavedPath != path) return;   // it didn't open
        EnhanceFromAlbumDone = EnhanceShownPictureAsync(null);
    }

    /// <summary>Done when the Album's last Enhance has put its picture in the Enhance tab (the checks wait on it).</summary>
    internal Task EnhanceFromAlbumDone { get; private set; } = Task.CompletedTask;

    /// <summary>Runs one waiting from before the Lightbox opened (called once it has).</summary>
    private void RunPendingBigger()
    {
        if (_pendingEnhance)
        {
            _pendingEnhance = false;
            if (_createSavedPath is { } saved) EnhanceFromAlbum(saved);
        }
        if (_pendingBigger is not { } factor) return;
        _pendingBigger = null;
        if (_createSavedPath is { } path) MakeBiggerFromAlbum(path, factor);
    }

    /// <summary>Done when the last "Make it bigger" has finished (the checks wait on it).</summary>
    internal Task BiggerDone { get; private set; } = Task.CompletedTask;

    internal Task MakeBiggerAsync(int factor) => BiggerDone = MakeBiggerCoreAsync(factor);

    private async Task MakeBiggerCoreAsync(int factor)
    {
        if (_busy || _enlarging) { ImgStatus.Text = "The Lightbox is busy. Make it bigger when it's done."; return; }
        if (OtherGpuWork?.Invoke() is { } other) { ImgStatus.Text = other; return; }
        if (PictureUpscaler.Pick(_settings) is not { } upscaler) { ShowBiggerMenu(); return; }

        string source;
        try { source = ShownPicturePath("bigger-source.png"); }
        catch (Exception ex) { ImgStatus.Text = "Couldn't make it bigger: " + ex.Message; return; }
        var recipe = ReadRecipe(source);
        string target;
        try { target = BiggerPath(source, factor); }
        catch (Exception ex) { ImgStatus.Text = "Couldn't make it bigger: " + ex.Message; return; }

        var word = factor == 2 ? "twice" : "four times";
        _enlarging = true;
        _biggerCts = new CancellationTokenSource();
        string? note = null;
        SetEnlargingUi(true);
        InferenceStateChanged?.Invoke();
        ImgStatus.Text = $"Making it {word} as big…";
        var clock = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (!_enlarging) return;
                GenProgressBar.Value = p * 100;
                // At the end the engine writes the picture, which takes a while when it's big
                ImgStatus.Text = (p >= 1 ? "Saving the bigger picture…" : $"Making it {word} as big… {p:P0}") + (note is null ? "" : "  " + note);
            });
            void Note(string text) => Dispatcher.UIThread.Post(() => note = text);
            // The built-in engine whenever it's installed (faster, and its own process), even with classic painting on
            var classic = PictureUpscaler.EngineTool() is null;
            var (w, h) = await PictureUpscaler.MakeBiggerAsync(source, upscaler, factor, target, classic, progress, Note, _biggerCts.Token);
            if (_settings.LastUpscalerName != Path.GetFileName(upscaler))
            {
                _settings.LastUpscalerName = Path.GetFileName(upscaler);
                try { _saveSettings(); } catch { }
            }
            if (recipe is not null)
                WriteRecipe(target, recipe with { Width = w, Height = h, Mode = $"Bigger {factor}x", Created = DateTime.Now });
            _enlarging = false;   // so the album rail and the print take the new picture
            if (IsClosed) return;
            ShowAlbumPicture(target);
            RefreshAlbum();
            var secs = clock.Elapsed.TotalSeconds;
            ImgStatus.Text = $"Made it {word} as big: {w} × {h}, in {(secs < 90 ? $"{secs:0} seconds" : $"{secs / 60:0.#} minutes")}. It's in your album.";
        }
        catch (OperationCanceledException) { if (!IsClosed) ImgStatus.Text = "Stopped. The picture wasn't made bigger."; }
        catch (Exception ex) { if (!IsClosed) ImgStatus.Text = "Couldn't make it bigger: " + ex.Message; }
        finally
        {
            _enlarging = false;
            _biggerCts?.Dispose();
            _biggerCts = null;
            if (!IsClosed) SetEnlargingUi(false);
            InferenceStateChanged?.Invoke();
            if (!IsClosed) RefreshChatAvailability();
        }
    }

    private void SetEnlargingUi(bool on)
    {
        MakeBiggerText.Text = on ? "Stop" : "Make it bigger";
        ToolTip.SetTip(MakeBiggerBtn, on ? "Stop making it bigger" : "Make a bigger copy of this picture, with sharp detail: twice or four times as big");
        foreach (var child in ResultActionBar.Children)
            if (!ReferenceEquals(child, MakeBiggerBtn)) child.IsEnabled = !on;
        GenProgressBar.Value = 0;
        GenProgressBar.IsVisible = on;
        TimeRemainingLabel.IsVisible = false;
        RefreshChatAvailability();
    }

    /// <summary>
    /// "talkbuddy_20261125_052514_a_red_fox.png" made twice as big becomes "talkbuddy_&lt;now&gt;_a_red_fox_2x.png"
    /// in the album (newest first, so it sits at the top); enhanced, "..._a_red_fox_enhanced_2x.png".
    /// </summary>
    internal string BiggerPath(string source, int factor, string kind = "")
    {
        var tag = kind.Length > 0 ? kind + "_" : "";
        var folder = GenerationsFolderPath;
        Directory.CreateDirectory(folder);
        var stem = Path.GetFileNameWithoutExtension(source);
        var m = Regex.Match(stem, @"^talkbuddy(?:_edit)?_\d{8}_\d{6}_?(.*)$", RegexOptions.IgnoreCase);
        var words = m.Success ? m.Groups[1].Value : stem;
        words = Regex.Replace(words, @"(_(?:enhanced_)?\d+x)+(_\d+)?$", "");   // made bigger before (and its same-second _2)
        words = new string(words.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        if (words.Length > 30) words = words[..30].TrimEnd('_');
        if (words.Length == 0) words = "picture";
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var path = Path.Combine(folder, $"talkbuddy_{stamp}_{words}_{tag}{factor}x.png");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"talkbuddy_{stamp}_{words}_{tag}{factor}x_{n}.png");
        return path;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Video Studio's takes (every try at an idea, newest last), the album rail it shares with the
// Lightbox (pictures and clips from the album folder), and the pictures a clip starts from.
public partial class VideoStudioWindow
{
    /// <summary>One take: a saved clip and what made it.</summary>
    internal sealed class Take
    {
        public required string Path { get; init; }
        public int N { get; init; }
        public string Mode { get; init; } = "describe";
        public string Prompt { get; init; } = "";
        /// <summary>The description it was filmed from when prompt enhancement rewrote the words, and who wrote it.</summary>
        public string? Description { get; init; }
        public string? DescribedBy { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Frames { get; set; }
        public double Fps { get; init; } = 16;
        public long Seed { get; init; }
        public List<VideoStyleUse> Styles { get; init; } = [];
        public int ContinuesN { get; init; }
        public List<int> Joins { get; init; } = [];
        public Bitmap? Thumb { get; set; }
        public bool FromAlbum { get; init; }
        /// <summary>2 or 4 for a take that is another one made bigger with new detail (Enhance), else 0.</summary>
        public int EnhanceFactor { get; init; }
        public bool Enhanced => EnhanceFactor > 0 || Mode == "enhance";
    }

    private readonly List<Take> _takes = [];
    private Take? _selected;
    private int _nextTakeNumber = 1;

    private static readonly JsonSerializerOptions RecipeJson = new() { WriteIndented = true };

    internal static string RecipePathFor(string clipPath) => Path.ChangeExtension(clipPath, ".recipe.json");

    internal static VideoRecipe? ReadRecipe(string clipPath)
    {
        try
        {
            var path = RecipePathFor(clipPath);
            if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024) return null;
            return JsonSerializer.Deserialize<VideoRecipe>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    // ── Takes ───────────────────────────────────────────────────────────────

    private void SelectTake(Take? take)
    {
        _selected = take;
        RefreshTakes();
        if (take is null)
        {
            StopPlayback();
            StageImage.Source = null;
            EmptyStage.IsVisible = !IsWorking;
            RefreshPlayerButtons();
        }
        else _ = ShowTake(take);
        RefreshKeep();
        if (_mode == "keep") RefreshShapes();
        RefreshChoices();
    }

    private void RefreshTakes()
    {
        TakesList.Children.Clear();
        TakeCountText.Text = _takes.Count switch { 0 => "", 1 => "1 take", var n => $"{n} takes" };
        if (_takes.Count == 0)
        {
            TakesList.Children.Add(new TextBlock
            {
                Classes = { "hint" }, Margin = new Thickness(6, 4),
                Text = "Each time you press Film it, a new take lands here so you can compare them. Clips from the album can be opened here too.",
            });
            return;
        }
        foreach (var take in _takes)
        {
            bool on = ReferenceEquals(take, _selected);
            var card = new StackPanel { Spacing = 0 };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(new Border
            {
                Width = 64, Height = 40, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 11, 0),
                BorderThickness = new Thickness(1), BorderBrush = Res("GlassEdge"), Background = Res("InputBg"),
                Child = new Image { Source = take.Thumb, Stretch = Stretch.UniformToFill },
            });
            var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = take.FromAlbum ? $"Take {take.N} (from the album)" : $"Take {take.N}", FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Res("TextPrimary") });
            words.Children.Add(new TextBlock { Text = $"{Math.Max(0, take.Frames - 1) / take.Fps:0.0} s · {take.Width} × {take.Height}", Classes = { "hint" }, FontSize = 11.5 });
            var bigger = take.EnhanceFactor == 4 ? "four times as big" : take.EnhanceFactor == 2 ? "twice as big" : "bigger";
            var how = take.Mode switch
            {
                "picture" => "From a picture", "firstlast" => "First and last",
                "keep" => take.ContinuesN > 0 ? $"Continues Take {take.ContinuesN}" : "Continued",
                "enhance" => take.ContinuesN > 0 ? $"Take {take.ContinuesN}, {bigger}" : $"Enhanced, {bigger}",
                _ => "Described",
            };
            words.Children.Add(new TextBlock { Text = take.Seed > 0 ? $"{how} · seed {take.Seed}" : how, Classes = { "hint" }, FontSize = 11.5 });
            if (take.Styles.Count > 0)
                words.Children.Add(new TextBlock
                {
                    Text = "Styles: " + string.Join(", ", take.Styles.Select(s => s.Name)), FontSize = 11.5, Foreground = Res("TextAccent"),
                    TextWrapping = TextWrapping.Wrap,
                });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            var select = new Button
            {
                Theme = ThemeOf("HearthRow"), Content = row, Padding = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            var tip = string.IsNullOrWhiteSpace(take.Prompt) ? Path.GetFileName(take.Path) : take.Prompt;
            if (take.Description is { Length: > 0 } filmedFrom) tip += $"\n\n{take.DescribedBy ?? "Detailed description"}: {filmedFrom}";
            ToolTip.SetTip(select, new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
            select.Click += (_, _) => { if (!ReferenceEquals(_selected, take)) SelectTake(take); };
            card.Children.Add(select);

            if (on)
            {
                var actions = new WrapPanel { Margin = new Thickness(8, 0, 8, 10) };
                var keep = SmallPill("IconArrow", "Keep going", "Film what happens next, joined on to this take", on: true);
                keep.Click += (_, _) => { if (!IsWorking) { SetMode("keep"); } };
                var last = SmallPill("IconPicture", "Last frame", "Start a new clip from this take's last frame", on: false);
                last.Click += async (_, _) => await UseLastFrameAsync(take);
                var show = SmallIconButton("IconFolder", "Show the file");
                show.Click += (_, _) => OpenFolder(Path.GetDirectoryName(take.Path) ?? AlbumFolder, take.Path);
                var del = SmallIconButton("IconTrash", "Delete this take (it goes to the Recycle Bin)");
                del.Click += (_, _) => DeleteTake(take);
                if (!take.Enhanced) actions.Children.Add(keep);   // Keep going films at the take's own size
                actions.Children.Add(last);
                var enhance = SmallPill("IconSparkle", "Enhance", "Make this take bigger with real new detail (RelayVSR). It becomes a new take, with its sound", on: false);
                enhance.Name = "EnhanceTakeBtn";
                enhance.Click += (_, _) => { if (!IsWorking) EnhanceMenu(take).ShowAt(enhance); };
                actions.Children.Add(enhance);
                if ((take.Description ?? take.Prompt) is { Length: > 0 })
                {
                    var reuse = SmallPill("IconCopy", "Reuse words", take.Description is null
                        ? "Put this take's words back in the box, to change them or film again"
                        : "Put the description this take was filmed from in the box, to change it or film it again", on: false);
                    reuse.Click += (_, _) => ReuseWords(take);
                    actions.Children.Add(reuse);
                }
                if (ClipExport.Available)
                {
                    var mp4 = SmallPill("IconDownload", "Save as MP4", "Save this take as an MP4 video (with its sound): plays on phones, in chat apps and on websites", on: false);
                    mp4.Click += async (_, _) => await SaveMp4Async(take.Path);
                    actions.Children.Add(mp4);
                }
                actions.Children.Add(show); actions.Children.Add(del);
                card.Children.Add(actions);

                // What prompt enhancement turned the words into: this is what the video model was given
                if (take.Description is { Length: > 0 } description)
                {
                    var said = new StackPanel { Spacing = 3, Margin = new Thickness(12, 0, 12, 10) };
                    said.Children.Add(new TextBlock { Text = take.DescribedBy ?? "Detailed description", FontSize = 11.5, Foreground = Res("TextAccent") });
                    var body = new TextBlock
                    {
                        Text = description, Classes = { "hint" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
                        MaxLines = 5, TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    ToolTip.SetTip(body, new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
                    said.Children.Add(body);
                    card.Children.Add(said);
                }
            }
            TakesList.Children.Add(new Border
            {
                Child = card, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
                Background = on ? Res("AccentSoftBg") : Brushes.Transparent,
                BorderBrush = on ? Res("AccentBorder") : Brushes.Transparent,
            });
        }
    }

    private Button SmallPill(string icon, string text, string tip, bool on)
    {
        var b = new Button { Theme = ThemeOf("HearthPill"), Classes = { "small" }, Content = IconText(icon, text), Margin = new Thickness(0, 0, 6, 6) };
        b.Classes.Set("on", on);
        ToolTip.SetTip(b, tip);
        return b;
    }

    private Button SmallIconButton(string icon, string tip)
    {
        var b = new Button
        {
            Theme = ThemeOf("HearthGhost"), Width = 30, Height = 30, Margin = new Thickness(0, 0, 4, 6),
            Content = new HearthIcon { Data = Geometry(icon), Size = 14 },
        };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private bool _savingMp4;

    /// <summary>"Save as MP4": asks where (Videos to start with), then writes it in the background.</summary>
    private async Task SaveMp4Async(string clipPath)
    {
        if (_savingMp4) { SetStatus("Already saving an MP4; one moment."); return; }
        if (!File.Exists(clipPath)) { SetStatus("That take's file isn't there any more."); return; }
        var target = await AskMp4Path(this, clipPath);
        if (target is null) return;
        _savingMp4 = true;
        try
        {
            SetStatus("Saving as MP4…");
            await ClipExport.ExportAsync(clipPath, target, new Progress<double>(p => SetStatus($"Saving as MP4… {p:P0}")));
            SetStatus($"Saved {Path.GetFileName(target)} in {Path.GetDirectoryName(target)}.");
        }
        catch (Exception ex) { SetStatus("Couldn't save the MP4. " + ex.Message); }
        finally { _savingMp4 = false; }
    }

    /// <summary>Where to save an MP4: a save dialog starting in Videos, named after the clip. Null when cancelled.</summary>
    internal static async Task<string?> AskMp4Path(TopLevel owner, string clipPath)
    {
        var videos = await owner.StorageProvider.TryGetWellKnownFolderAsync(Avalonia.Platform.Storage.WellKnownFolder.Videos);
        var file = await owner.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save the clip as an MP4",
            SuggestedFileName = Path.GetFileNameWithoutExtension(clipPath) + ".mp4",
            DefaultExtension = "mp4",
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType("MP4 video") { Patterns = ["*.mp4"] }],
            SuggestedStartLocation = videos,
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    private void DeleteTake(Take take)
    {
        if (IsWorking) return;
        bool binned = RecycleBin.TryDelete(take.Path);
        if (binned) RecycleBin.TryDelete(RecipePathFor(take.Path));
        int index = _takes.IndexOf(take);
        _takes.Remove(take);
        take.Thumb?.Dispose();
        SetStatus(binned ? $"Take {take.N} went to the Recycle Bin." : $"Take {take.N} is off the list (its file couldn't be moved to the Recycle Bin).");
        SelectTake(_takes.Count == 0 ? null : _takes[Math.Clamp(index, 0, _takes.Count - 1)]);
        RefreshAlbum();
    }

    /// <summary>"Reuse words": what the take was filmed from goes back in the box (long descriptions are then filmed as written).</summary>
    private void ReuseWords(Take take)
    {
        if (IsWorking) return;
        PromptBox.Text = take.Description ?? take.Prompt;
        PromptBox.CaretIndex = PromptBox.Text.Length;
        PromptBox.Focus();
        SetStatus(take.Description is null
            ? $"Take {take.N}'s words are in the box."
            : $"The description Take {take.N} was filmed from is in the box. Change anything you like; long descriptions are filmed as written.");
    }

    /// <summary>"Last frame": the take's last frame becomes the start picture of a new clip.</summary>
    private async Task UseLastFrameAsync(Take take)
    {
        if (IsWorking) return;
        try
        {
            var png = await Task.Run(() => AnimatedFrames.LastFramePng(File.ReadAllBytes(take.Path)))
                      ?? throw new InvalidOperationException("the clip couldn't be read");
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Temp");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"video-last-frame-take{take.N}.png");
            await File.WriteAllBytesAsync(path, png);
            _pictureNames[path] = $"Last frame of Take {take.N}";
            ForgetThumb(path);
            _startPicture = path;
            SetMode("picture");
            SetStatus($"The last frame of Take {take.N} is the start picture now.");
        }
        catch (Exception ex) { SetStatus($"Couldn't take the last frame: {ex.Message}"); }
    }

    /// <summary>A clip from the album becomes a take here (if it isn't one already) and plays.</summary>
    private readonly HashSet<string> _opening = new(StringComparer.OrdinalIgnoreCase);

    private async Task OpenClipAsync(string path)
    {
        var existing = _takes.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) { SelectTake(existing); return; }
        if (!_opening.Add(path)) return;   // already on its way (a quick second click)
        try { await OpenNewClipAsync(path); }
        finally { _opening.Remove(path); }
    }

    private async Task OpenNewClipAsync(string path)
    {
        var recipe = ReadRecipe(path);
        var thumb = await Task.Run(() => AnimatedFrames.FirstFrameThumb(path, 160));
        var info = await Task.Run(() => AnimatedFrames.Info(path));
        if (info is null) { thumb?.Dispose(); SetStatus($"Couldn't open {Path.GetFileName(path)}."); return; }
        var take = new Take
        {
            Path = path, N = _nextTakeNumber++, Mode = recipe?.Mode ?? "picture", Prompt = recipe?.Prompt ?? "",
            Width = info.Value.Width, Height = info.Value.Height, Frames = info.Value.Frames, Fps = recipe?.Fps ?? AviClip.ReadFps(path) ?? WebpFps(path) ?? 16, Seed = recipe?.Seed ?? 0,
            Styles = recipe?.Styles?.ToList() ?? [], Thumb = thumb, FromAlbum = true,
            Description = recipe?.Description, DescribedBy = recipe?.DescribedBy, EnhanceFactor = recipe?.EnhanceFactor ?? 0,
        };
        _takes.Add(take);
        SelectTake(take);
    }

    // ── The album rail ──────────────────────────────────────────────────────

    private const int AlbumLimit = 10;
    private int _albumGeneration;

    /// <summary>The newest pictures and clips in the album folder, newest first.</summary>
    internal static List<string> AlbumItems(string folder, int limit)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            var dir = new DirectoryInfo(folder);
            return dir.EnumerateFiles("talkbuddy*.png").Concat(dir.EnumerateFiles("talkbuddy_video_*.webp")).Concat(dir.EnumerateFiles("talkbuddy_video_*.avi"))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(limit).Select(f => f.FullName).ToList();
        }
        catch { return []; }
    }

    /// <summary>An animated WebP's frame rate from its first frame's length, or null.</summary>
    private static double? WebpFps(string path)
    {
        try
        {
            using var codec = SkiaSharp.SKCodec.Create(path);
            int ms = codec?.FrameInfo is { Length: > 0 } info ? info[0].Duration : 0;
            return ms > 0 ? ClipExport.Tidy(1000.0 / ms) : null;
        }
        catch { return null; }
    }

    /// <summary>Opens a clip (from the Lightbox album) as a take, and plays it.</summary>
    public void OpenClip(string path)
    {
        if (IsWorking) return;
        _ = OpenClipAsync(path);
    }

    /// <summary>True for a TalkBuddy clip file (animated WebP, or AVI with sound).</summary>
    internal static bool IsClipFile(string path) => IsClip(path);

    private static bool IsClip(string path) =>
        path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".avi", StringComparison.OrdinalIgnoreCase);

    private async void RefreshAlbum()
    {
        int generation = ++_albumGeneration;
        var folder = AlbumFolder;
        var items = await Task.Run(() =>
        {
            var list = new List<(string Path, Bitmap? Thumb, string Tip)>();
            foreach (var path in AlbumItems(folder, AlbumLimit))
            {
                Bitmap? thumb = null;
                string tip = Path.GetFileNameWithoutExtension(path);
                if (IsClip(path))
                {
                    thumb = AnimatedFrames.FirstFrameThumb(path, 96);
                    if (ReadRecipe(path) is { Prompt.Length: > 0 } r) tip = r.Prompt;
                }
                else
                {
                    try { using var fs = File.OpenRead(path); thumb = Bitmap.DecodeToWidth(fs, 96); } catch { }
                    if (ImageGenWindow.ReadRecipe(path) is { Prompt.Length: > 0 } r) tip = r.Prompt;
                }
                list.Add((path, thumb, tip));
            }
            return list;
        });
        if (generation != _albumGeneration || IsClosedWindow)
        {
            foreach (var t in items) t.Thumb?.Dispose();
            return;
        }
        ClearAlbumThumbs();
        foreach (var (path, thumb, tip) in items)
        {
            if (thumb is null) continue;
            var face = new Grid();
            face.Children.Add(new Image { Source = thumb, Stretch = Stretch.UniformToFill });
            if (IsClip(path))
                face.Children.Add(new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Margin = new Thickness(3),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new SolidColorBrush(Color.Parse("#C80E0D16")),
                    Child = new HearthIcon { Data = Geometry("IconPlay"), Size = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        [TextElement.ForegroundProperty] = Res("TextAccent") },
                });
            var btn = new Button
            {
                Theme = ThemeOf("HearthRow"), Padding = new Thickness(0), Width = 48, Height = 48, Tag = path,
                HorizontalAlignment = HorizontalAlignment.Center,
                Content = new Border
                {
                    Width = 44, Height = 44, CornerRadius = new CornerRadius(8), ClipToBounds = true,
                    BorderThickness = new Thickness(1), BorderBrush = Res("GlassEdge"), Child = face,
                },
            };
            ToolTip.SetTip(btn, new TextBlock
            {
                Text = (IsClip(path) ? "Clip: " : "Picture: ") + tip, MaxWidth = 280, TextWrapping = TextWrapping.Wrap,
                MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            btn.Click += async (_, _) =>
            {
                if (IsWorking || !File.Exists(path)) return;
                if (IsClip(path)) await OpenClipAsync(path);
                else UsePicture(path);
            };
            AlbumThumbs.Items.Add(btn);
        }
    }

    private void ClearAlbumThumbs()
    {
        foreach (var old in AlbumThumbs.Items.OfType<Button>())
            if (old.Content is Border { Child: Grid g } && g.Children.OfType<Image>().FirstOrDefault()?.Source is Bitmap b) b.Dispose();
        AlbumThumbs.Items.Clear();
    }

    // ── The pictures a clip starts from ─────────────────────────────────────

    private string? _startPicture, _firstPicture, _lastPicture;
    private string _activeSlot = "first";
    private readonly Dictionary<string, Bitmap> _pictureThumbs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pictureNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Uses a picture: in First and last it fills the slot being picked (then moves on to the other
    /// slot); otherwise it becomes the start picture of a From a picture clip.
    /// </summary>
    public void UsePicture(string path)
    {
        if (IsWorking) return;
        if (_mode == "firstlast")
        {
            if (_activeSlot == "first") { _firstPicture = path; _activeSlot = "last"; }
            else { _lastPicture = path; _activeSlot = "first"; }
            RefreshStartPictures();
            RefreshShapes();
            RefreshChoices();
            return;
        }
        _startPicture = path;
        SetMode("picture");
    }

    private async void OpenPictureBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (IsWorking) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a picture", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        UsePicture(path);
    }

    private void SlotBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string slot }) return;
        _activeSlot = slot;
        RefreshStartPictures();
        SetStatus($"Pick the {slot} picture in the album on the left, or open one with the + button.");
    }

    private static (int W, int H)? PictureSize(string? path) =>
        path is not null && File.Exists(path) ? ImageGenService.ReadImageSize(path) : null;

    private Bitmap? Thumb(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        if (_pictureThumbs.TryGetValue(path, out var b)) return b;
        try
        {
            using var fs = File.OpenRead(path);
            var thumb = Bitmap.DecodeToWidth(fs, 220);
            _pictureThumbs[path] = thumb;
            return thumb;
        }
        catch { return null; }
    }

    private void ForgetThumb(string path)
    {
        if (_pictureThumbs.Remove(path, out var b) && !IsShown(b)) b.Dispose();
    }

    private bool IsShown(Bitmap b) =>
        ReferenceEquals(StartPicImage.Source, b) || ReferenceEquals(FirstSlotImage.Source, b) || ReferenceEquals(LastSlotImage.Source, b);

    private string PictureName(string? path)
    {
        if (path is null) return "";
        if (_pictureNames.TryGetValue(path, out var n)) return n;
        return ImageGenWindow.ReadRecipe(path) is { Prompt.Length: > 0 } r ? r.Prompt : Path.GetFileNameWithoutExtension(path);
    }

    private void RefreshStartPictures()
    {
        StartPicImage.Source = Thumb(_startPicture);
        StartPicText.Text = _startPicture is null ? "No picture yet" : PictureName(_startPicture);
        ToolTip.SetTip(StartPicText, StartPicText.Text);

        FirstSlotImage.Source = Thumb(_firstPicture);
        LastSlotImage.Source = Thumb(_lastPicture);
        FirstSlotText.Text = _firstPicture is null ? "First: pick one" : "First";
        LastSlotText.Text = _lastPicture is null ? "Last: pick one" : "Last";
        FirstSlotFrame.BorderBrush = _activeSlot == "first" ? Res("TextAccent") : Res("GlassEdge");
        LastSlotFrame.BorderBrush = _activeSlot == "last" ? Res("TextAccent") : Res("GlassEdge");
        FirstSlotText.Foreground = _activeSlot == "first" ? Res("TextAccent") : Res("TextMuted");
        LastSlotText.Foreground = _activeSlot == "last" ? Res("TextAccent") : Res("TextMuted");
    }

    private void DisposePictureThumbs()
    {
        StartPicImage.Source = FirstSlotImage.Source = LastSlotImage.Source = null;
        foreach (var b in _pictureThumbs.Values) b.Dispose();
        _pictureThumbs.Clear();
    }

    // ── Keep going ──────────────────────────────────────────────────────────

    private void RefreshKeep()
    {
        if (_selected is null)
        {
            KeepTitle.Text = "Pick a take to continue";
            KeepBaseText.Text = "";
            KeepAddText.Text = $"+ {_seconds} s";
            KeepBaseImage.Source = null;
            return;
        }
        int baseFrames = Math.Max(2, _selected.Frames), addFrames = FramesForChoice();
        KeepTitle.Text = $"Continuing Take {_selected.N}";
        KeepBar.ColumnDefinitions = new ColumnDefinitions($"{baseFrames - 1}*,{addFrames - 1}*");
        KeepBaseImage.Source = _selected.Thumb;
        KeepBaseText.Text = $"{(baseFrames - 1) / _selected.Fps:0.0} s";
        KeepAddText.Text = $"+ {_seconds} s";
    }
}

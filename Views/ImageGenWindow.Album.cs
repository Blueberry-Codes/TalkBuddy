using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TalkBuddy.Helpers;

namespace TalkBuddy.Views;

// The Lightbox album: the newest pictures and video clips from the generations folder as thumbnails on
// the left rail, like the chat journal. Each auto-saved picture gets a small "recipe" file beside it
// (prompt, model, seed, size...) so choosing it from the album can bring the prompt back; a clip (with a
// small play mark) opens in the Video Studio as a take.
public partial class ImageGenWindow
{
    private const int AlbumLimit = 7;
    private int _albumGeneration;

    /// <summary>What was used to make a picture. Saved as "{picture}.recipe.json".</summary>
    public sealed record PictureRecipe(
        string Prompt, string NegativePrompt, string Model, long Seed, int Width, int Height,
        int Steps, float Cfg, string Sampler, string Mode, float? Strength, DateTime Created);

    private static readonly JsonSerializerOptions RecipeJson = new() { WriteIndented = true };

    private string GenerationsFolderPath => string.IsNullOrEmpty(_settings.GenerationsFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Generations")
        : _settings.GenerationsFolder;

    public static string RecipePathFor(string picturePath) => Path.ChangeExtension(picturePath, ".recipe.json");

    public static void WriteRecipe(string picturePath, PictureRecipe recipe)
    {
        try { File.WriteAllText(RecipePathFor(picturePath), JsonSerializer.Serialize(recipe, RecipeJson)); }
        catch { /* the picture itself is what matters; a missing recipe only loses the prompt recall */ }
    }

    public static PictureRecipe? ReadRecipe(string picturePath)
    {
        try
        {
            var path = RecipePathFor(picturePath);
            if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024) return null;
            return JsonSerializer.Deserialize<PictureRecipe>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    /// <summary>The newest TalkBuddy pictures and video clips in the generations folder, newest first.</summary>
    public static List<string> AlbumPictures(string folder, int limit)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            var dir = new DirectoryInfo(folder);
            return dir.EnumerateFiles("talkbuddy*.png")
                .Concat(dir.EnumerateFiles("talkbuddy_video_*.webp")).Concat(dir.EnumerateFiles("talkbuddy_video_*.avi"))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(limit).Select(f => f.FullName).ToList();
        }
        catch { return []; }
    }

    private static bool IsAlbumClip(string path) => VideoStudioWindow.IsClipFile(path);

    private async void RefreshAlbum()
    {
        int generation = ++_albumGeneration;
        var folder = GenerationsFolderPath;
        var thumbs = await Task.Run(() =>
        {
            var list = new List<(string Path, Bitmap? Thumb, PictureRecipe? Recipe, string? ClipWords)>();
            foreach (var path in AlbumPictures(folder, AlbumLimit))
            {
                Bitmap? thumb = null;
                if (IsAlbumClip(path))
                {
                    thumb = TalkBuddy.Helpers.AnimatedFrames.FirstFrameThumb(path, 96);
                    list.Add((path, thumb, null, VideoStudioWindow.ReadRecipe(path)?.Prompt));
                    continue;
                }
                try { using var fs = File.OpenRead(path); thumb = Bitmap.DecodeToWidth(fs, 96); } catch { }
                list.Add((path, thumb, ReadRecipe(path), null));
            }
            return list;
        });
        if (generation != _albumGeneration || IsClosed)
        {
            foreach (var t in thumbs) t.Thumb?.Dispose();
            return;
        }

        foreach (var old in AlbumThumbs.Items.OfType<Button>())
            if (old.Content is Panel { Children: [Border { Child: Image { Source: Bitmap b } }, ..] }) b.Dispose();
        AlbumThumbs.Items.Clear();
        foreach (var (path, thumb, recipe, clipWords) in thumbs)
        {
            if (thumb is null) continue;
            bool clip = IsAlbumClip(path);
            var when = File.GetLastWriteTime(path);
            var tip = new StackPanel { MaxWidth = 280, Spacing = 2 };
            tip.Children.Add(new TextBlock
            {
                Text = recipe is { Prompt.Length: > 0 } ? recipe.Prompt : clipWords is { Length: > 0 } ? clipWords : Path.GetFileNameWithoutExtension(path),
                TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            tip.Children.Add(new TextBlock
            {
                Text = when.ToString("ddd d MMM, HH:mm") + (recipe is null ? "" : "  ·  " + Path.GetFileNameWithoutExtension(recipe.Model))
                     + (clip ? "  ·  a video clip: opens in the Video Studio" : ""),
                FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
            });
            var frame = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(8), ClipToBounds = true,
                BorderThickness = new Thickness(1), BorderBrush = (IBrush?)this.FindResource("GlassEdge"),
                Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill },
            };
            var face = new Panel { Width = 44, Height = 44, Children = { frame } };
            if (clip)
            {
                // A small play mark in the corner: this one moves
                face.Children.Add(new Border
                {
                    Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 3, 3),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new SolidColorBrush(Color.FromArgb(200, 10, 12, 18)),
                    Child = new TalkBuddy.Controls.HearthIcon
                    {
                        Data = this.FindResource("IconPlay") as Geometry, Size = 10, StrokeWidth = 2.2,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                });
            }
            var btn = new Button
            {
                Theme = (Avalonia.Styling.ControlTheme)Application.Current!.Resources["HearthRow"]!,
                Padding = new Thickness(0), Width = 48, Height = 48, Tag = path,
                HorizontalAlignment = HorizontalAlignment.Center,
                Content = face,
            };
            ToolTip.SetTip(btn, tip);
            btn.ContextMenu = AlbumThumbMenu(path);
            btn.Click += AlbumThumb_Click;
            AlbumThumbs.Items.Add(btn);
        }
    }

    private void AlbumThumb_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) ShowAlbumPicture(path);
    }

    /// <summary>"Show in folder" under the print: Explorer opens with the picture's album file selected.</summary>
    private void ShowInFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (SavedFileOf(_lastBitmap) is not { } path)
        {
            ImgStatus.Text = "This picture isn't in the album. Use the save button on the frame to keep a copy.";
            return;
        }
        ImgStatus.Text = FileLocation.Show(path) is { } why
            ? "Couldn't open the folder: " + why
            : "Opened its folder, with the picture selected.";
    }

    /// <summary>Right-click on an album thumbnail: open it, or show it in its folder.</summary>
    private ContextMenu AlbumThumbMenu(string path)
    {
        var open = new MenuItem { Header = IsAlbumClip(path) ? "Open in the Video Studio" : "Open" };
        open.Click += (_, _) => ShowAlbumPicture(path);
        var show = new MenuItem { Header = "Show in folder" };
        show.Click += (_, _) =>
        {
            if (FileLocation.Show(path) is { } why) ImgStatus.Text = "Couldn't open the folder: " + why;
        };
        return new ContextMenu { Items = { open, show } };
    }

    private bool _openedOnce;
    private string? _pendingAlbumPicture;

    /// <summary>
    /// Shows a picture from the album on the print, its description back in the box (a clip opens in the Video
    /// Studio instead). Used by the rail and by the Album window; waits for the Lightbox to open if it hasn't yet.
    /// </summary>
    public void ShowAlbumPicture(string path)
    {
        if (!_openedOnce) { _pendingAlbumPicture = path; return; }
        if (!File.Exists(path)) { ImgStatus.Text = "That picture isn't in the album any more."; return; }
        if (_busy || _enlarging) { ImgStatus.Text = "The Lightbox is busy. Open the picture again when it's done."; return; }
        if (IsAlbumClip(path))
        {
            ImgStatus.Text = "Opened in the Video Studio.";
            OpenVideoStudioRequested?.Invoke(path);
            return;
        }
        Bitmap picture;
        try { using var fs = File.OpenRead(path); picture = new Bitmap(fs); }
        catch (Exception ex) { ImgStatus.Text = $"Couldn't open that picture: {ex.Message}"; return; }

        if (_editMode) SetEditMode(false);
        var old = _createBitmap;
        _createBitmap = picture;
        _createSavedPath = path;   // "Edit this picture" reuses the file instead of writing a copy
        RefreshImageView();
        ReleaseUnused(old);

        var recipe = ReadRecipe(path);
        if (recipe is not null)
        {
            PromptBox.Text = recipe.Prompt;
            NegPromptBox.Text = recipe.NegativePrompt;
            var seed = recipe.Seed == -1 ? "a random seed" : $"seed {recipe.Seed}";
            LastSeedLabel.Text = $"Made with {seed} · {recipe.Width}×{recipe.Height} · {recipe.Steps} steps · {Path.GetFileNameWithoutExtension(recipe.Model)}"
                + (recipe.Mode.StartsWith("Bigger", StringComparison.Ordinal) ? " · made bigger"
                   : recipe.Mode.StartsWith("Enhanced", StringComparison.Ordinal) ? " · enhanced" : "");
            LastSeedLabel.IsVisible = true;
            ImgStatus.Text = "From your album. Its prompt is back in the box if you want another take.";
        }
        else
        {
            LastSeedLabel.IsVisible = false;
            ImgStatus.Text = "From your album.";
        }
    }

    private static bool IsWithin(Visual v, Visual ancestor)
    {
        for (Visual? cur = v; cur is not null; cur = Avalonia.VisualTree.VisualExtensions.GetVisualParent(cur))
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    private void PaintingBtn_Click(object? sender, RoutedEventArgs e)
    {
        // Fresh rows each time the card opens (online features may have been switched since)
        if (!PaintingPopup.IsOpen) UpdateModelRequirements();
        PaintingPopup.IsOpen = !PaintingPopup.IsOpen;
    }
}

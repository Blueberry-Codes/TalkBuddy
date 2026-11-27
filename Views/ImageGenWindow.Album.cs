using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TalkBuddy.Views;

// The Lightbox album: the newest pictures from the generations folder as thumbnails on the left
// rail, like the chat journal. Each auto-saved picture gets a small "recipe" file beside it
// (prompt, model, seed, size...) so choosing it from the album can bring the prompt back.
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

    /// <summary>The newest TalkBuddy pictures in the generations folder, newest first.</summary>
    public static List<string> AlbumPictures(string folder, int limit)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            return new DirectoryInfo(folder).EnumerateFiles("talkbuddy*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(limit).Select(f => f.FullName).ToList();
        }
        catch { return []; }
    }

    private async void RefreshAlbum()
    {
        int generation = ++_albumGeneration;
        var folder = GenerationsFolderPath;
        var thumbs = await Task.Run(() =>
        {
            var list = new List<(string Path, Bitmap? Thumb, PictureRecipe? Recipe)>();
            foreach (var path in AlbumPictures(folder, AlbumLimit))
            {
                Bitmap? thumb = null;
                try { using var fs = File.OpenRead(path); thumb = Bitmap.DecodeToWidth(fs, 96); } catch { }
                list.Add((path, thumb, ReadRecipe(path)));
            }
            return list;
        });
        if (generation != _albumGeneration || IsClosed)
        {
            foreach (var t in thumbs) t.Thumb?.Dispose();
            return;
        }

        foreach (var old in AlbumThumbs.Items.OfType<Button>())
            if (old.Content is Border { Child: Image { Source: Bitmap b } }) b.Dispose();
        AlbumThumbs.Items.Clear();
        foreach (var (path, thumb, recipe) in thumbs)
        {
            if (thumb is null) continue;
            var when = File.GetLastWriteTime(path);
            var tip = new StackPanel { MaxWidth = 280, Spacing = 2 };
            tip.Children.Add(new TextBlock
            {
                Text = recipe is { Prompt.Length: > 0 } ? recipe.Prompt : Path.GetFileNameWithoutExtension(path),
                TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            tip.Children.Add(new TextBlock
            {
                Text = when.ToString("ddd d MMM, HH:mm") + (recipe is null ? "" : "  ·  " + Path.GetFileNameWithoutExtension(recipe.Model)),
                FontSize = 11, Opacity = 0.7,
            });
            var btn = new Button
            {
                Theme = (Avalonia.Styling.ControlTheme)Application.Current!.Resources["HearthRow"]!,
                Padding = new Thickness(0), Width = 48, Height = 48, Tag = path,
                HorizontalAlignment = HorizontalAlignment.Center,
                Content = new Border
                {
                    Width = 44, Height = 44, CornerRadius = new CornerRadius(8), ClipToBounds = true,
                    BorderThickness = new Thickness(1), BorderBrush = (IBrush?)this.FindResource("GlassEdge"),
                    Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill },
                },
            };
            ToolTip.SetTip(btn, tip);
            btn.Click += AlbumThumb_Click;
            AlbumThumbs.Items.Add(btn);
        }
    }

    private void AlbumThumb_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string path } || !File.Exists(path)) return;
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
            LastSeedLabel.Text = $"Made with {seed} · {recipe.Width}×{recipe.Height} · {recipe.Steps} steps · {Path.GetFileNameWithoutExtension(recipe.Model)}";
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

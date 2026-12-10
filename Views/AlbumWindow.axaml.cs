using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// The whole album: every picture and clip TalkBuddy made (the Lightbox and Video Studio rails show only the newest
/// few), newest first, grouped by when they were made. Tiles come a page at a time as the list scrolls, so a
/// thousand pictures don't all load at once. A picture opens in the Lightbox, a clip in the Video Studio; each tile
/// can be kept as a favorite, asked about in chat, or moved to the Recycle Bin.
/// </summary>
public partial class AlbumWindow : Window
{
    internal enum Filter { All, Pictures, Clips, Favorites }
    internal sealed record Item(string Path, bool Clip, DateTime When);

    private sealed class Tile(Item item, Panel root, Image image, Border badge, HearthIcon star)
    {
        public Item Item { get; } = item;
        public Panel Root { get; } = root;
        public Image Image { get; } = image;
        public Border Badge { get; } = badge;
        public HearthIcon Star { get; } = star;
    }

    private sealed record Section(string Name, TextBlock Header, WrapPanel Wrap);

    internal const int Page = 48;
    private const int TileSize = 168, ThumbWidth = 240;

    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly string _folder;
    private List<Item> _all = [];
    private List<Item> _shown = [];
    private int _placed;
    private Filter _filter = Filter.All;
    private int _generation;
    private bool _placing, _closed;
    private readonly List<Section> _sections = [];
    private readonly Dictionary<string, Tile> _tiles = new(StringComparer.OrdinalIgnoreCase);

    public Action<string>? OpenPictureRequested { get; set; }
    public Action<string>? OpenClipRequested { get; set; }
    public Action<string>? AskAboutRequested { get; set; }
    /// <summary>"Make it bigger": the picture and how many times as big (2 or 4). The Lightbox does it.</summary>
    public Action<string, int>? MakeBiggerRequested { get; set; }
    /// <summary>"Enhance in the Lightbox": the picture opens in the Lightbox's Enhance tab (bigger, with real new detail).</summary>
    public Action<string>? EnhanceRequested { get; set; }
    /// <summary>A picture or clip went to the Recycle Bin: the Lightbox's and Video Studio's rails look again.</summary>
    public Action? AlbumChanged { get; set; }
    /// <summary>Moves a file to the Recycle Bin. The checks swap in a plain delete (never the real Recycle Bin).</summary>
    internal Func<string, bool> DeleteFile { get; set; } = RecycleBin.TryDelete;
    /// <summary>Done after each load and page of tiles (the checks wait on it).</summary>
    internal Task Settled { get; private set; } = Task.CompletedTask;

    public AlbumWindow() : this(new AppSettings(), () => { }, "") { }

    public AlbumWindow(AppSettings settings, Action saveSettings, string folder)
    {
        InitializeComponent();
        _settings = settings;
        _saveSettings = saveSettings;
        _folder = folder;
        Scroller.ScrollChanged += (_, _) => MaybePlaceMore();
        // Opening, and coming back after making something elsewhere: look at the folder again
        Activated += (_, _) => Settled = ReloadAsync(keepIfSame: true);
        Closed += (_, _) => { _closed = true; ++_generation; ForgetTiles(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    // ── What's in the folder ────────────────────────────────────────────────

    /// <summary>Every TalkBuddy picture and clip in the folder, newest first.</summary>
    internal static List<Item> List(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            var dir = new DirectoryInfo(folder);
            return dir.EnumerateFiles("talkbuddy*.png").Select(f => new Item(f.FullName, false, f.LastWriteTime))
                .Concat(dir.EnumerateFiles("talkbuddy_video_*.webp").Concat(dir.EnumerateFiles("talkbuddy_video_*.avi"))
                    .Select(f => new Item(f.FullName, true, f.LastWriteTime)))
                .OrderByDescending(i => i.When).ToList();
        }
        catch { return []; }
    }

    /// <summary>The heading a picture sits under: Today, Yesterday, Earlier this week, then its month.</summary>
    internal static string SectionName(DateTime when, DateTime now)
    {
        var today = now.Date;
        var day = when.Date;
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        if (day > today.AddDays(-7) && day < today) return "Earlier this week";
        return when.ToString(when.Year == today.Year ? "MMMM" : "MMMM yyyy");
    }

    private async Task ReloadAsync(bool keepIfSame)
    {
        var folder = _folder;
        var items = await Task.Run(() => List(folder));
        if (_closed) return;
        if (keepIfSame && _placed > 0 && items.Select(i => i.Path).SequenceEqual(_all.Select(i => i.Path), StringComparer.OrdinalIgnoreCase)) return;
        _all = items;
        await Rebuild();
    }

    private bool IsFavorite(string path) =>
        _settings.AlbumFavorites.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    private Task Rebuild()
    {
        ++_generation;
        _placing = false;   // a page still loading for the old list finds the generation moved on and stops
        ForgetTiles();
        Sections.Children.Clear();
        _sections.Clear();
        _placed = 0;
        _shown = _filter switch
        {
            Filter.Pictures => _all.Where(i => !i.Clip).ToList(),
            Filter.Clips => _all.Where(i => i.Clip).ToList(),
            Filter.Favorites => _all.Where(i => IsFavorite(i.Path)).ToList(),
            _ => _all.ToList(),
        };
        RefreshCounts();
        Scroller.Offset = default;
        return PlaceMore();
    }

    private void RefreshCounts()
    {
        int pictures = _all.Count(i => !i.Clip), clips = _all.Count - pictures, favorites = _all.Count(i => IsFavorite(i.Path));
        CountText.Text = _all.Count == 0 ? "Nothing here yet"
            : string.Join("  ·  ", new[]
            {
                pictures > 0 ? $"{pictures:N0} {(pictures == 1 ? "picture" : "pictures")}" : null,
                clips > 0 ? $"{clips:N0} {(clips == 1 ? "clip" : "clips")}" : null,
                favorites > 0 ? $"{favorites:N0} {(favorites == 1 ? "favorite" : "favorites")}" : null,
            }.Where(s => s is not null));
        EmptyPanel.IsVisible = _shown.Count == 0;
        EmptyText.Text = _filter switch
        {
            Filter.Pictures => "No pictures yet. Make one in the Lightbox, or ask your soul to paint one in chat.",
            Filter.Clips => "No clips yet. The Video Studio makes them, from words or from a picture.",
            Filter.Favorites => "No favorites yet. Point at a picture and press its star to keep it here.",
            _ => "Nothing here yet. Pictures from the Lightbox and clips from the Video Studio gather here.",
        };
    }

    // ── Tiles, a page at a time ─────────────────────────────────────────────

    private void MaybePlaceMore()
    {
        if (_placing || _closed || _placed >= _shown.Count) return;
        if (Scroller.Offset.Y + Scroller.Viewport.Height >= Scroller.Extent.Height - 700) Settled = PlaceMore();
    }

    private async Task PlaceMore()
    {
        if (_placing || _closed || _placed >= _shown.Count) return;
        _placing = true;
        int generation = _generation;
        var batch = _shown.Skip(_placed).Take(Page).ToList();
        _placed += batch.Count;
        var now = DateTime.Now;
        var tiles = new List<Tile>();
        foreach (var item in batch)
        {
            var name = SectionName(item.When, now);
            if (_sections.Count == 0 || _sections[^1].Name != name) AddSection(name);
            var tile = MakeTile(item);
            _sections[^1].Wrap.Children.Add(tile.Root);
            tiles.Add(tile);
        }

        // Thumbnails and words are read in the background (a clip reads only its first frame)
        var loaded = await Task.Run(() => batch.Select(i => (Thumb: ThumbOf(i), Words: WordsOf(i))).ToList());
        if (generation != _generation || _closed)
        {
            foreach (var l in loaded) l.Thumb?.Dispose();
            return;
        }
        for (int k = 0; k < tiles.Count; k++)
        {
            var tile = tiles[k];
            if (loaded[k].Thumb is { } thumb)
            {
                tile.Image.Source = thumb;
                _ = Motion.FadeIn(tile.Image, 240, Math.Min(k, 16) * 16);
            }
            ToolTip.SetTip(tile.Root, TipFor(tile.Item, loaded[k].Words));
        }
        _placing = false;
        // A tall window may still have room below: check once the new tiles are laid out
        Dispatcher.UIThread.Post(MaybePlaceMore, DispatcherPriority.Background);
    }

    private static Bitmap? ThumbOf(Item item)
    {
        try
        {
            if (item.Clip) return AnimatedFrames.FirstFrameThumb(item.Path, ThumbWidth);
            using var fs = File.OpenRead(item.Path);
            return Bitmap.DecodeToWidth(fs, ThumbWidth);
        }
        catch { return null; }
    }

    private static string? WordsOf(Item item) =>
        item.Clip ? VideoStudioWindow.ReadRecipe(item.Path)?.Prompt : ImageGenWindow.ReadRecipe(item.Path)?.Prompt;

    private object TipFor(Item item, string? words)
    {
        var tip = new StackPanel { MaxWidth = 300, Spacing = 3 };
        tip.Children.Add(new TextBlock
        {
            Text = words is { Length: > 0 } ? words : Path.GetFileNameWithoutExtension(item.Path),
            TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        tip.Children.Add(new TextBlock
        {
            Text = item.When.ToString("dddd d MMMM yyyy, HH:mm") + (item.Clip ? "  ·  a clip: opens in the Video Studio" : "  ·  opens in the Lightbox"),
            FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
        });
        return tip;
    }

    private void AddSection(string name)
    {
        var header = new TextBlock
        {
            Text = name, FontFamily = (FontFamily?)this.FindResource("SerifFont") ?? FontFamily.Default, FontSize = 18,
            Foreground = Res("TextPrimary"), Margin = new Thickness(2, _sections.Count == 0 ? 6 : 22, 0, 12),
        };
        var wrap = new WrapPanel();
        Sections.Children.Add(header);
        Sections.Children.Add(wrap);
        _sections.Add(new Section(name, header, wrap));
    }

    private Tile MakeTile(Item item)
    {
        var image = new Image { Stretch = Stretch.UniformToFill };
        var frame = new Border
        {
            Width = TileSize, Height = TileSize, CornerRadius = new CornerRadius(14), ClipToBounds = true,
            BorderThickness = new Thickness(1), BorderBrush = Res("GlassEdge"), Background = Res("InputBg"),
            Child = image, RenderTransformOrigin = RelativePoint.Center,
        };
        frame.Classes.Add("frame");
        // A real button (keyboard, screen readers and Windows' accessibility tools can open it); the star, chat and
        // bin sit beside it in the tile, not inside it
        var open = new Button
        {
            Content = frame, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(14), Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        open.Classes.Add("tileOpen");
        open.Click += (_, _) => Open(item);
        AutomationProperties.SetName(open, (item.Clip ? "Clip from " : "Picture from ") + item.When.ToString("d MMMM, HH:mm"));

        var root = new Panel { Width = TileSize, Height = TileSize, Margin = new Thickness(0, 0, 14, 14) };
        root.Classes.Add("tile");
        root.Children.Add(open);

        if (item.Clip)
        {
            root.Children.Add(new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(9),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(200, 10, 12, 18)), IsHitTestVisible = false,
                Child = new HearthIcon { Data = Find<Geometry>("IconPlay"), Size = 12, StrokeWidth = 2.2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        }

        // The star stays on a favorite's corner; the buttons come up on hover
        var badge = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(9),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(200, 10, 12, 18)), IsHitTestVisible = false,
            IsVisible = IsFavorite(item.Path),
            Child = new HearthIcon { Data = Find<Geometry>("IconStar"), Size = 12, StrokeWidth = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        if (Res("TextAccent") is { } accent) TextElement.SetForeground(badge.Child!, accent);
        root.Children.Add(badge);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        };
        actions.Classes.Add("actions");
        var star = new HearthIcon { Data = Find<Geometry>("IconStar"), Size = 13, StrokeWidth = 2 };
        actions.Children.Add(ActionButton(star, IsFavorite(item.Path) ? "Take out of favorites" : "Keep as a favorite", () => ToggleFavorite(item)));
        if (!item.Clip && AskAboutRequested is not null)
            actions.Children.Add(ActionButton(new HearthIcon { Data = Find<Geometry>("IconChatBubble"), Size = 13, StrokeWidth = 2 },
                "Ask about it in chat", () => AskAbout(item)));
        actions.Children.Add(ActionButton(new HearthIcon { Data = Find<Geometry>("IconTrash"), Size = 13, StrokeWidth = 2 },
            "Move to the Recycle Bin", () => Delete(item)));
        root.Children.Add(actions);

        var tile = new Tile(item, root, image, badge, star);
        root.ContextMenu = MenuFor(tile);
        _tiles[item.Path] = tile;
        StyleStar(tile);
        return tile;
    }

    private Button ActionButton(HearthIcon icon, string tip, Action click)
    {
        var button = new Button { Content = icon };
        button.Classes.Add("tileAction");
        if (Find<ControlTheme>("HearthGhost") is { } ghost) button.Theme = ghost;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, e) => { e.Handled = true; click(); };
        return button;
    }

    private ContextMenu MenuFor(Tile tile)
    {
        var item = tile.Item;
        var menu = new ContextMenu();
        void Add(string text, Action act) { var m = new MenuItem { Header = text }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        Add(item.Clip ? "Open in the Video Studio" : "Open in the Lightbox", () => Open(item));
        var fav = new MenuItem();
        fav.Click += (_, _) => ToggleFavorite(item);
        menu.Opening += (_, _) => fav.Header = IsFavorite(item.Path) ? "Take out of favorites" : "Keep as a favorite";
        menu.Items.Add(fav);
        if (!item.Clip && AskAboutRequested is not null) Add("Ask about it in chat", () => AskAbout(item));
        if (!item.Clip && MakeBiggerRequested is { } bigger)
        {
            var sub = new MenuItem { Header = "Make it bigger" };
            foreach (var (text, factor) in new[] { ("Twice as big", 2), ("Four times as big", 4) })
            {
                var m = new MenuItem { Header = text };
                m.Click += (_, _) =>
                {
                    StatusText.Text = "Making it bigger in the Lightbox.";
                    bigger(item.Path, factor);
                };
                sub.Items.Add(m);
            }
            if (EnhanceRequested is { } enhance)
            {
                sub.Items.Add(new Separator());
                var m = new MenuItem { Header = "With new detail: Enhance in the Lightbox…" };
                m.Click += (_, _) =>
                {
                    StatusText.Text = "Opened in the Lightbox's Enhance tab.";
                    enhance(item.Path);
                };
                sub.Items.Add(m);
            }
            menu.Items.Add(sub);
        }
        if (item.Clip && ClipExport.Available) Add("Save as MP4…", () => _ = SaveMp4Async(item));
        Add("Show in folder", () => ShowInFolder(item.Path));
        menu.Items.Add(new Separator());
        Add("Move to the Recycle Bin", () => Delete(item));
        return menu;
    }

    private void StyleStar(Tile tile)
    {
        bool on = IsFavorite(tile.Item.Path);
        tile.Badge.IsVisible = on;
        if (on && Res("TextAccent") is { } accent) TextElement.SetForeground(tile.Star, accent);
        else tile.Star.ClearValue(TextElement.ForegroundProperty);
        if (tile.Star.Parent is Button b)
        {
            var tip = on ? "Take out of favorites" : "Keep as a favorite";
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, tip);
        }
    }

    // ── What the tiles do ───────────────────────────────────────────────────

    private void Open(Item item)
    {
        if (!File.Exists(item.Path)) { StatusText.Text = "That file isn't there any more."; RemoveTile(item); return; }
        if (item.Clip) { StatusText.Text = "Opened in the Video Studio."; OpenClipRequested?.Invoke(item.Path); }
        else { StatusText.Text = "Opened in the Lightbox."; OpenPictureRequested?.Invoke(item.Path); }
    }

    private void AskAbout(Item item)
    {
        if (!File.Exists(item.Path)) { StatusText.Text = "That file isn't there any more."; RemoveTile(item); return; }
        StatusText.Text = "Added to your message in the chat window.";
        AskAboutRequested?.Invoke(item.Path);
    }

    internal void ToggleFavorite(Item item)
    {
        var name = Path.GetFileName(item.Path);
        bool now = !IsFavorite(item.Path);
        if (now) _settings.AlbumFavorites.Add(name);
        else _settings.AlbumFavorites.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        try { _saveSettings(); } catch { /* kept for this session; saved with the next change */ }
        if (_tiles.TryGetValue(item.Path, out var tile))
        {
            StyleStar(tile);
            if (now) _ = Motion.Pulse(tile.Badge, 1.3);
        }
        StatusText.Text = now ? "Kept as a favorite." : "Taken out of your favorites.";
        if (_filter == Filter.Favorites && !now) RemoveTile(item);
        else RefreshCounts();
    }

    internal void Delete(Item item)
    {
        bool gone;
        try { gone = !File.Exists(item.Path) || DeleteFile(item.Path); }
        catch { gone = false; }
        if (!gone) { StatusText.Text = "Couldn't move it to the Recycle Bin. Another program may be using it."; return; }
        try { if (ImageGenWindow.RecipePathFor(item.Path) is var recipe && File.Exists(recipe)) DeleteFile(recipe); } catch { }
        if (_settings.AlbumFavorites.RemoveAll(n => string.Equals(n, Path.GetFileName(item.Path), StringComparison.OrdinalIgnoreCase)) > 0)
            try { _saveSettings(); } catch { }
        _all.Remove(item);
        RemoveTile(item);
        StatusText.Text = "Moved to the Recycle Bin. You can bring it back from there.";
        AlbumChanged?.Invoke();
    }

    private void RemoveTile(Item item)
    {
        _all.RemoveAll(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase) && !File.Exists(i.Path));
        int at = _shown.FindIndex(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) { _shown.RemoveAt(at); if (at < _placed) _placed--; }
        if (_tiles.Remove(item.Path, out var tile))
        {
            var section = _sections.FirstOrDefault(s => s.Wrap.Children.Contains(tile.Root));
            section?.Wrap.Children.Remove(tile.Root);
            (tile.Image.Source as IDisposable)?.Dispose();
            tile.Image.Source = null;
            if (section is { Wrap.Children.Count: 0 })
            {
                Sections.Children.Remove(section.Header);
                Sections.Children.Remove(section.Wrap);
                _sections.Remove(section);
            }
        }
        RefreshCounts();
        MaybePlaceMore();
    }

    private bool _savingMp4;

    private async Task SaveMp4Async(Item item)
    {
        if (_savingMp4) { StatusText.Text = "Already saving an MP4; one moment."; return; }
        var target = await VideoStudioWindow.AskMp4Path(this, item.Path);
        if (target is null) return;
        _savingMp4 = true;
        try
        {
            StatusText.Text = "Saving as MP4…";
            await ClipExport.ExportAsync(item.Path, target, new Progress<double>(p => StatusText.Text = $"Saving as MP4… {p:P0}"));
            StatusText.Text = $"Saved {Path.GetFileName(target)}.";
        }
        catch (Exception ex) { StatusText.Text = "Couldn't save the MP4. " + ex.Message; }
        finally { _savingMp4 = false; }
    }

    private void ShowInFolder(string path)
    {
        if (FileLocation.Show(path) is { } why) StatusText.Text = "Couldn't open the folder: " + why;
    }

    private void OpenFolderBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (FileLocation.Open(_folder) is { } why) StatusText.Text = $"Couldn't open the album folder ({_folder}): {why}";
    }

    private void FilterBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<Filter>(tag, out var filter)) return;
        ShowOnly(filter);
    }

    internal Task ShowOnly(Filter filter)
    {
        _filter = filter;
        foreach (var (button, f) in new[] { (ShowAllBtn, Filter.All), (ShowPicturesBtn, Filter.Pictures), (ShowClipsBtn, Filter.Clips), (ShowFavoritesBtn, Filter.Favorites) })
            if (Find<ControlTheme>(f == filter ? "HearthTabOn" : "HearthTab") is { } theme) button.Theme = theme;
        StatusText.Text = "";
        return Settled = Rebuild();
    }

    private void ForgetTiles()
    {
        foreach (var tile in _tiles.Values)
        {
            (tile.Image.Source as IDisposable)?.Dispose();
            tile.Image.Source = null;
        }
        _tiles.Clear();
    }

    // ── For the checks ──────────────────────────────────────────────────────

    internal int TileCount => _tiles.Count;
    internal IReadOnlyList<string> SectionNames => _sections.Select(s => s.Name).ToList();
    internal IReadOnlyList<Item> Shown => _shown;
    internal int ThumbsShown => _tiles.Values.Count(t => t.Image.Source is not null);

    private IBrush? Res(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;
    private T? Find<T>(string key) where T : class => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as T : null;
}

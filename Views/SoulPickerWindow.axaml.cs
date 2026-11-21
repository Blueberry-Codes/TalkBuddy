using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TalkBuddy.Controls;
using TalkBuddy.Models;
using TalkBuddy.Services;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace TalkBuddy.Views;

/// <summary>
/// Quick soul picker (Hearth): glowing rows, one click switches. Returns the chosen
/// <see cref="SoulPreset"/>, or null; <see cref="OpenLibraryRequested"/> is true when the person asked
/// for the full Souls window instead.
/// </summary>
public partial class SoulPickerWindow : Window
{
    private readonly IReadOnlyList<SoulPreset> _allSouls;
    private readonly List<string>              _favorites;
    private readonly string?                   _currentName;
    private readonly Action                    _onFavoritesChanged;

    /// <summary>True when the window closed because "Make or change souls" was pressed.</summary>
    public bool OpenLibraryRequested { get; private set; }

    public SoulPickerWindow()
    {
        InitializeComponent();
        _allSouls = []; _favorites = []; _onFavoritesChanged = () => { };
    }

    public SoulPickerWindow(IReadOnlyList<SoulPreset> souls, List<string> favorites, string? currentName, Action onFavoritesChanged)
    {
        InitializeComponent();
        _allSouls           = souls;
        _favorites          = favorites;
        _currentName        = currentName;
        _onFavoritesChanged = onFavoritesChanged;
        Rebuild("");
        Opened += (_, _) => FocusCurrent();
    }

    private static string DisplayName(string name) =>
        name.EndsWith(" Default", StringComparison.OrdinalIgnoreCase) ? name[..^" Default".Length] : name;

    private bool IsCurrent(SoulPreset s) => s.Name.Equals(_currentName ?? "", StringComparison.OrdinalIgnoreCase);

    private void Rebuild(string filter)
    {
        var search = filter.Trim();
        var favSet = new HashSet<string>(_favorites, StringComparer.OrdinalIgnoreCase);
        var visible = _allSouls.Where(s => search.Length == 0
                                           || s.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                           || s.Description.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();

        var favs = visible.Where(s => favSet.Contains(s.Name))
                          .OrderBy(s => _favorites.FindIndex(f => f.Equals(s.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        var rest = visible.Where(s => !favSet.Contains(s.Name)).ToList();

        FavsList.ItemsSource = favs.Select(s => BuildRow(s, true)).ToList();
        AllList.ItemsSource  = rest.Select(s => BuildRow(s, false)).ToList();
        FavsHeader.IsVisible = favs.Count > 0;
        FavsList.IsVisible   = favs.Count > 0;
        AllHeader.IsVisible  = rest.Count > 0;
        AllList.IsVisible    = rest.Count > 0;
        EmptyLabel.IsVisible = visible.Count == 0;
    }

    private IBrush Res(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    private T? Find<T>(string key) where T : class =>
        this.TryFindResource(key, ActualThemeVariant, out var v) ? v as T : null;

    private Control BuildRow(SoulPreset soul, bool favorite)
    {
        var colors = SoulColors.For(soul);
        var orb = new PresenceOrb
        {
            Width = 30, Height = 30, GlowReach = 1.1, Animate = false,
            Core = colors.Core, Edge = colors.Edge, Deep = colors.Deep, VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        var name = new TextBlock
        {
            Text = DisplayName(soul.Name), FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Res("TextPrimary", Brushes.White),
        };
        if (Find<FontFamily>("SerifFont") is { } serif) name.FontFamily = serif;
        text.Children.Add(name);
        if (!string.IsNullOrWhiteSpace(soul.Description))
            text.Children.Add(new TextBlock
            {
                Text = soul.Description, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Res("TextMuted", Brushes.Gray),
            });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(orb);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (IsCurrent(soul))
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center,
                Background = Res("AccentSoftBg", Brushes.Transparent),
                Child = new TextBlock { Text = "talking now", FontSize = 10, Foreground = Res("TextAccent", Brushes.Orange) },
            };
            Grid.SetColumn(chip, 2);
            grid.Children.Add(chip);
        }

        var row = new Button { Content = grid, Tag = soul, Padding = new Thickness(12, 9) };
        if (Find<Avalonia.Styling.ControlTheme>("HearthRow") is { } rowTheme) row.Theme = rowTheme;
        row.Classes.Add("soulRow");
        if (IsCurrent(soul)) row.Classes.Add("current");
        Avalonia.Automation.AutomationProperties.SetName(row, DisplayName(soul.Name));
        row.Click += (_, _) => Close(soul);

        var accent = Res("TextAccent", Brushes.Orange);
        var star = new Button
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0),
            Content = new AvPath
            {
                Data = Find<Geometry>("IconStar"), Width = 15, Height = 15, Stretch = Stretch.Uniform,
                Fill = favorite ? accent : Brushes.Transparent,
                Stroke = favorite ? accent : Res("TextMuted", Brushes.Gray), StrokeThickness = 1.4,
            },
        };
        if (Find<Avalonia.Styling.ControlTheme>("HearthGhost") is { } ghost) star.Theme = ghost;
        ToolTip.SetTip(star, favorite ? "Remove from favorites" : "Add to favorites (keeps it at the top)");
        Avalonia.Automation.AutomationProperties.SetName(star, favorite ? $"Remove {DisplayName(soul.Name)} from favorites" : $"Add {DisplayName(soul.Name)} to favorites");
        star.Click += (_, _) => ToggleFavorite(soul, favorite);

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 2) };
        line.Children.Add(row);
        Grid.SetColumn(star, 1);
        line.Children.Add(star);
        return line;
    }

    private void ToggleFavorite(SoulPreset soul, bool wasFavorite)
    {
        _favorites.RemoveAll(f => f.Equals(soul.Name, StringComparison.OrdinalIgnoreCase));
        if (!wasFavorite) _favorites.Insert(0, soul.Name);
        _onFavoritesChanged();
        Rebuild(SearchBox.Text ?? "");
    }

    /// <summary>The row buttons (in order), for keyboard focus and the checks.</summary>
    public IEnumerable<Button> Rows =>
        (FavsList.ItemsSource as IEnumerable<Control> ?? []).Concat(AllList.ItemsSource as IEnumerable<Control> ?? [])
            .OfType<Grid>().Select(g => g.Children.OfType<Button>().First());

    private void FocusCurrent()
    {
        var current = Rows.FirstOrDefault(b => b.Tag is SoulPreset s && IsCurrent(s));
        if (current is not null) { current.Focus(); current.BringIntoView(); }
        else SearchBox.Focus();
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) => Rebuild(SearchBox.Text ?? "");

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(null); e.Handled = true; }
    }

    private void LibraryBtn_Click(object? sender, RoutedEventArgs e)
    {
        OpenLibraryRequested = true;
        Close(null);
    }

    private void CancelBtn_Click(object? sender, RoutedEventArgs e) => Close(null);
}

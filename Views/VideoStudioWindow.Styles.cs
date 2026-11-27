using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TalkBuddy.Controls;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Video Studio's styles (LoRAs): "Blend in styles" lists the Wan LoRAs in the LoRA folder,
// grouped into looks, camera moves and speed-ups, and offers only those made for the model the
// current tab uses (the others are shown greyed with the model they were made for). Chosen
// styles sit under the words as chips with a strength slider.
public partial class VideoStudioWindow
{
    private IReadOnlyList<VideoStyles.Style> _styles = [];
    private readonly List<(VideoStyles.Style Style, double Strength)> _chosen = [];

    private void StylesBtn_Click(object? sender, RoutedEventArgs e)
    {
        StylesSheet.IsVisible = !StylesSheet.IsVisible;
        if (StylesSheet.IsVisible) MoreSheet.IsVisible = false;
        RefreshStylesUi();
    }

    private void MoreBtn_Click(object? sender, RoutedEventArgs e)
    {
        MoreSheet.IsVisible = !MoreSheet.IsVisible;
        if (MoreSheet.IsVisible) StylesSheet.IsVisible = false;
        MoreBtn.Classes.Set("on", MoreSheet.IsVisible);
        StylesBtn.Classes.Set("on", StylesSheet.IsVisible || _chosen.Count > 0);
        if (!MoreSheet.IsVisible) SaveChoices();   // things to avoid
    }

    private void DiceBtn_Click(object? sender, RoutedEventArgs e) =>
        SeedBox.Text = Random.Shared.NextInt64(100_000, 999_999_999).ToString();

    private void LoraFolderBtn_Click(object? sender, RoutedEventArgs e) =>
        OpenFolder(_settings.LoraModelsFolder, null);

    /// <summary>The chosen speed-up style that fits this tab's model, if any (it sets the steps).</summary>
    private VideoStyles.Style? ActiveSpeedUp()
    {
        var model = CurrentModel;
        return model is null ? null
            : _chosen.Select(c => c.Style).FirstOrDefault(s => s.Kind == VideoStyles.Kind.SpeedUp && s.Fits(model));
    }

    private void RefreshStylesUi()
    {
        var model = CurrentModel;
        StylesBtnText.Text = _chosen.Count == 0 ? "Styles" : $"Styles · {_chosen.Count}";
        StylesBtn.Classes.Set("on", StylesSheet.IsVisible || _chosen.Count > 0);
        MoreBtn.Classes.Set("on", MoreSheet.IsVisible);

        // The chips under the words
        ChosenStyles.Children.Clear();
        ChosenStyles.IsVisible = _chosen.Count > 0;
        if (_chosen.Count > 0)
            ChosenStyles.Children.Add(new TextBlock { Text = "Styles", Classes = { "hint" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) });
        foreach (var (style, strength) in _chosen.ToList())
        {
            bool fits = model is not null && style.Fits(model);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = fits ? style.Name : $"{style.Name} · not for this model", FontSize = 12.5,
                Foreground = Res("TextPrimary"), VerticalAlignment = VerticalAlignment.Center,
            });
            var value = new TextBlock { Text = strength.ToString("0.0"), FontSize = 11.5, Foreground = Res("TextAccent"), MinWidth = 22, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider
            {
                Width = 90, Minimum = 0.1, Maximum = 1.5, TickFrequency = 0.1, IsSnapToTickEnabled = true, Value = strength,
                VerticalAlignment = VerticalAlignment.Center, IsEnabled = fits,
            };
            ToolTip.SetTip(slider, $"How strong {style.Name} is");
            slider.ValueChanged += (_, e) =>
            {
                int i = _chosen.FindIndex(c => ReferenceEquals(c.Style, style));
                if (i >= 0) _chosen[i] = (style, Math.Round(e.NewValue, 1));
                value.Text = e.NewValue.ToString("0.0");
            };
            row.Children.Add(slider);
            row.Children.Add(value);
            var remove = new Button
            {
                Theme = ThemeOf("HearthGhost"), Width = 24, Height = 24, Content = new HearthIcon { Data = Geometry("IconX"), Size = 11, StrokeWidth = 2.4 },
            };
            ToolTip.SetTip(remove, $"Take out {style.Name}");
            remove.Click += (_, _) => { _chosen.RemoveAll(c => ReferenceEquals(c.Style, style)); RefreshStylesUi(); RefreshChoices(); };
            row.Children.Add(remove);
            var chip = new Border
            {
                Child = row, Height = 32, Padding = new Thickness(12, 0, 4, 0), CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 6, 6),
                BorderThickness = new Thickness(1), Opacity = fits ? 1 : 0.6,
                Background = fits ? Res("AccentSoftBg") : Brushes.Transparent, BorderBrush = fits ? Res("AccentBorder") : Res("GlassEdge"),
            };
            if (!fits) ToolTip.SetTip(chip, $"Made for {VideoStyles.FamilyName(style.Dim)}, so it's left out with {model?.Name ?? "this tab"}.");
            ChosenStyles.Children.Add(chip);
        }

        if (!StylesSheet.IsVisible) return;

        // The panel
        StylesIntroText.Text = model is null
            ? "Styles (LoRAs) from your LoRA folder. Pick a video model first; TalkBuddy then offers the styles made for it."
            : $"Styles (LoRAs) from your LoRA folder. TalkBuddy checks each file and offers the ones made for {model.Name}; the others wait for their own model.";
        StyleGroups.Children.Clear();
        if (_styles.Count == 0)
        {
            StyleGroups.Children.Add(new TextBlock
            {
                Classes = { "hint" },
                Text = string.IsNullOrWhiteSpace(_settings.LoraModelsFolder)
                    ? "No LoRA folder yet. Choose one in Settings > Pictures; Wan video LoRAs in it show up here."
                    : "No video styles in your LoRA folder yet. Wan LoRAs show up here; LoRAs made for pictures (SD, SDXL, FLUX) don't work on video.",
            });
            return;
        }
        var fitting = model is null ? [] : _styles.Where(s => s.Fits(model)).ToList();
        void Group(string title, IEnumerable<VideoStyles.Style> items, bool usable)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            var box = new StackPanel { Spacing = 8 };
            box.Children.Add(new TextBlock { Text = title, Classes = { "label" } });
            var wrap = new WrapPanel();
            foreach (var s in list) wrap.Children.Add(StyleCard(s, usable));
            box.Children.Add(wrap);
            StyleGroups.Children.Add(box);
        }
        Group("Looks", fitting.Where(s => s.Kind == VideoStyles.Kind.Look), true);
        Group("Camera moves", fitting.Where(s => s.Kind == VideoStyles.Kind.CameraMove), true);
        Group("Speed-ups", fitting.Where(s => s.Kind == VideoStyles.Kind.SpeedUp), true);
        Group("Made for other models", _styles.Except(fitting), false);
    }

    private Button StyleCard(VideoStyles.Style style, bool usable)
    {
        bool on = _chosen.Any(c => ReferenceEquals(c.Style, style));
        var (icon, kind) = style.Kind switch
        {
            VideoStyles.Kind.CameraMove => ("IconFilm", "Camera move"),
            VideoStyles.Kind.SpeedUp => ("IconBolt", $"Speed-up: {style.Steps} steps"),
            _ => ("IconSparkle", "A look"),
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        row.Children.Add(new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 0), Background = Res("AccentSoftBg"),
            Child = new HearthIcon { Data = Geometry(icon), Size = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                [TextElement.ForegroundProperty] = Res("TextAccent") },
        });
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = style.Name, FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(new TextBlock { Text = usable ? kind : $"Made for {VideoStyles.FamilyName(style.Dim)}", Classes = { "hint" }, FontSize = 11.5 });
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        if (on)
        {
            var check = new HearthIcon { Data = Geometry("IconCheck"), Size = 15, StrokeWidth = 2.6, VerticalAlignment = VerticalAlignment.Center,
                [TextElement.ForegroundProperty] = Res("TextAccent") };
            Grid.SetColumn(check, 2);
            row.Children.Add(check);
        }
        var card = new Button
        {
            Theme = ThemeOf("HearthRow"), Content = row, Width = 236, Padding = new Thickness(8), Margin = new Thickness(0, 0, 8, 8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = usable,
            Background = on ? Res("AccentSoftBg") : Res("InputBg"), BorderThickness = new Thickness(1),
            BorderBrush = on ? Res("AccentBorder") : Res("GlassEdge"), CornerRadius = new CornerRadius(14),
        };
        ToolTip.SetTip(card, style.File);
        card.Click += (_, _) =>
        {
            if (IsWorking) return;
            if (on) _chosen.RemoveAll(c => ReferenceEquals(c.Style, style));
            else
            {
                if (style.Kind == VideoStyles.Kind.SpeedUp) _chosen.RemoveAll(c => c.Style.Kind == VideoStyles.Kind.SpeedUp);   // one at a time
                _chosen.Add((style, 0.8));
                if (style.Kind == VideoStyles.Kind.SpeedUp) _chosen[^1] = (style, 1.0);
            }
            RefreshStylesUi();
            RefreshChoices();
        };
        return card;
    }
}

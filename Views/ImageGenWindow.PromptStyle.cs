using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// The small badge above the prompt that says what the chosen picture model reads: "Tag style model" (green) for Pony,
/// Illustrious, NoobAI, Anima and other tag-trained models, "Short prompts" for SD 1.5 and SDXL checkpoints, nothing for
/// models that read long descriptions. Hovering explains it with the model's own quality words; clicking adds them, or
/// lets the person say what the model really is when TalkBuddy guessed wrong (<see cref="PromptStyles"/>).
/// </summary>
public partial class ImageGenWindow
{
    /// <summary>The chosen model's inspection with the prompt style the person picked for it, or Unknown without a model.</summary>
    internal ModelArchInfo ChosenModelInfo()
    {
        var path = SelectedImageModelPath();
        if (path is null || !File.Exists(path)) return ModelArchInfo.Unknown;
        return PromptStyles.Apply(_imgGen.InspectModel(path), Path.GetFileName(path), _settings);
    }

    /// <summary>The prompt style for the chosen model (Descriptions without one).</summary>
    internal PromptStyle ChosenPromptStyle() => ChosenModelInfo().Style;

    private void UpdatePromptStyleChip()
    {
        var info = ChosenModelInfo();
        var style = info.Style;
        // A model that reads descriptions gets no badge, unless the person said so themselves: then a quiet one stays,
        // so the choice can be undone
        bool chosen = ChoseStyleForChosenModel();
        PromptStyleRow.IsVisible = (style.Form != PromptForm.Sentences || chosen) && !InEnhanceTab;
        if (!PromptStyleRow.IsVisible) return;

        bool tags = style.UsesTags;
        bool light = ActualThemeVariant == ThemeVariant.Light;
        IBrush Brush(string key, string fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : new SolidColorBrush(Color.Parse(fallback));
        if (tags)
        {
            var green = Color.Parse(light ? "#2E7D3E" : "#7FC88C");
            PromptStyleBadge.Background = new SolidColorBrush(green, 0.16);
            PromptStyleBadge.BorderBrush = new SolidColorBrush(green, 0.5);
            PromptStyleText.Foreground = new SolidColorBrush(green);
            PromptStyleIcon.SetValue(TextElement.ForegroundProperty, new SolidColorBrush(green));
            PromptStyleIcon.Data = (Geometry)this.FindResource("IconCheck")!;
            PromptStyleText.Text = "Tag style model";
        }
        else
        {
            PromptStyleBadge.Background = Brushes.Transparent;
            PromptStyleBadge.BorderBrush = Brush("GlassEdge", "#40FFFFFF");
            PromptStyleText.Foreground = Brush("TextMuted", "#A0A0A0");
            PromptStyleIcon.SetValue(TextElement.ForegroundProperty, Brush("TextMuted", "#A0A0A0"));
            PromptStyleIcon.Data = (Geometry)this.FindResource("IconInfo")!;
            PromptStyleText.Text = style.Form == PromptForm.Short ? "Short prompts" : "Descriptions";
        }
        ToolTip.SetTip(PromptStyleChip, PromptStyleTip(info, chosen));
    }

    private bool ChoseStyleForChosenModel() =>
        SelectedImageModelPath() is { } path && _settings.PromptStyleChoices.ContainsKey(Path.GetFileName(path));

    /// <summary>The badge's explanation: what the model reads, with its own quality words as examples.</summary>
    internal static string PromptStyleTip(ModelArchInfo info, bool chosen)
    {
        var style = info.Style;
        var whose = chosen ? " You chose this for this model." : "";
        if (!style.UsesTags)
            return $"{style.Name}: this model {style.Note}.{whose}\nClick if it's really a tag style model (Pony, Illustrious, NoobAI...)"
                   + (chosen ? ", or to let TalkBuddy tell again." : ".");
        var quality = style.Quality.Length > 0
            ? $" It also knows quality words such as {style.Quality}; they go first."
            : "";
        return $"Tag style model ({style.Name}): it {style.Note}, for example: {PromptStyles.ExampleTags}.{quality} " +
               $"Please keep this in mind when prompting.{whose}\n" +
               (style.Quality.Length > 0 ? "Click to add the quality words. " : "") + "Polish writes the whole prompt as tags for it.";
    }

    private void PromptStyleChip_Click(object? sender, RoutedEventArgs e) => PromptStyleMenu().ShowAt(PromptStyleChip);

    internal MenuFlyout PromptStyleMenu()
    {
        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.TopEdgeAlignedLeft };
        var path = SelectedImageModelPath();
        if (path is null || !File.Exists(path)) return menu;
        var fileName = Path.GetFileName(path);
        var detected = _imgGen.InspectModel(path).Style;
        var style = PromptStyles.For(_imgGen.InspectModel(path), fileName, _settings);

        if (style.UsesTags && style.Quality.Length > 0)
        {
            bool has = style.HasQualityWords(PromptBox.Text);
            var add = new MenuItem
            {
                Name = "AddQualityWordsItem",
                Header = has ? "The quality words are in the prompt" : $"Add its quality words  ·  {style.Quality}".Replace("_", "__"),
                IsEnabled = !has,
            };
            add.Click += (_, _) => AddQualityWords();
            menu.Items.Add(add);
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(new MenuItem { Header = "What this model reads:", IsEnabled = false });
        bool chosen = _settings.PromptStyleChoices.ContainsKey(fileName);
        void Choice(string header, string? key, bool isChecked)
        {
            var item = new MenuItem
            {
                Name = "StyleChoice_" + (key ?? "auto"),
                Header = header,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = isChecked,
            };
            item.Click += (_, _) => ChoosePromptStyle(fileName, key);
            menu.Items.Add(item);
        }
        Choice($"Let TalkBuddy tell  ·  {detected.Name}", null, !chosen);
        foreach (var s in PromptStyles.Choices)
            Choice(s.UsesTags ? $"{s.Name} tags" : s.Name, s.Key, chosen && style.Key == s.Key);
        return menu;
    }

    /// <summary>Remembers the person's choice for this model file (null: TalkBuddy's own guess again).</summary>
    internal void ChoosePromptStyle(string fileName, string? key)
    {
        if (key is null) _settings.PromptStyleChoices.Remove(fileName);
        else _settings.PromptStyleChoices[fileName] = key;
        try { _saveSettings(); } catch { }
        UpdatePromptStyleChip();
        var style = ChosenPromptStyle();
        ImgStatus.Text = key is null
            ? $"TalkBuddy tells from the file again: {style.Name}."
            : style.UsesTags ? $"Prompts for this model are now written as {style.Name} tags (polish and /picture in chat)."
            : $"Prompts for this model are now written as {style.Name.ToLowerInvariant()}.";
    }

    /// <summary>Puts the chosen model's quality words in front of the prompt, and its usual words to avoid when that box is empty.</summary>
    internal void AddQualityWords()
    {
        var style = ChosenPromptStyle();
        if (!style.UsesTags || style.Quality.Length == 0) return;
        PromptBox.Text = style.WithQualityWords(PromptBox.Text);
        bool avoid = string.IsNullOrWhiteSpace(NegPromptBox.Text) && style.Negative.Length > 0;
        if (avoid) NegPromptBox.Text = style.Negative;
        ImgStatus.Text = $"Added {style.Name}'s quality words." +
            (avoid ? " Its usual words to avoid are in Advanced, Things to avoid." : "");
    }
}

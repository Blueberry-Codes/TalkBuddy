using System;
using System.IO;
using System.Linq;
using Avalonia.Interactivity;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// Smart defaults: apply the model family's recommended resolution / steps / CFG / sampler.
// Runs automatically when a different model is picked, and from the 🎯 Best for Model button.
public partial class ImageGenWindow
{
    private void BestForModelBtn_Click(object? sender, RoutedEventArgs e) => ApplyRecommendedSettings(announceUnknown: true);

    /// <summary>Applies the selected model's recipe. Returns false (settings untouched) if there is none.</summary>
    private bool ApplyRecommendedSettings(bool announceUnknown)
    {
        if (_busy) return false;
        var path = SelectedImageModelPath();
        if (path is null || !File.Exists(path))
        {
            if (announceUnknown) ImgStatus.Text = "Pick a model first, then Best settings for this model (in Advanced) sets it up.";
            return false;
        }
        var recipe = ImageRecipes.For(_imgGen.InspectModel(path), Path.GetFileName(path));
        if (recipe is null)
        {
            if (announceUnknown) ImgStatus.Text = "TalkBuddy doesn't know the best settings for this model type yet, so your current settings are kept.";
            return false;
        }

        StepsBox.Text   = recipe.Steps.ToString();
        CfgSlider.Value = recipe.Cfg;
        CfgLabel.Text   = $"{recipe.Cfg:F1}";
        var sampler = SamplerCombo.Items.Cast<string?>()
            .FirstOrDefault(s => string.Equals(s, recipe.Sampler, StringComparison.OrdinalIgnoreCase));
        if (sampler is not null) SamplerCombo.SelectedItem = sampler;
        KarrasCheck.IsChecked = recipe.Karras;

        // Size: keep the current shape, use the family's native long side.
        string size;
        if (_editMode)
        {
            ApplyEditLongSide(recipe.LongSide);
            if (int.TryParse(_createWidth, out var cw) && int.TryParse(_createHeight, out var ch))
            {
                var (w, h) = ImageRecipes.ScaleToLongSide(cw, ch, recipe.LongSide);
                _createWidth = w.ToString(); _createHeight = h.ToString();
            }
            size = $"{WidthBox.Text}×{HeightBox.Text}";
        }
        else
        {
            var cur = (W: int.TryParse(WidthBox.Text, out var w0) ? w0 : 512, H: int.TryParse(HeightBox.Text, out var h0) ? h0 : 512);
            var (w, h) = ImageRecipes.ScaleToLongSide(cur.W, cur.H, recipe.LongSide);
            WidthBox.Text = w.ToString(); HeightBox.Text = h.ToString();
            size = $"{w}×{h}";
        }

        ImgStatus.Text = $"Using {recipe.Family} settings: {size}, {recipe.Steps} steps, CFG {recipe.Cfg:0.#}, "
                       + $"{recipe.Sampler}{(recipe.Karras ? " + Karras" : "")}. You can still change any of them.";
        return true;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// Smart defaults: apply the model family's recommended resolution / steps / CFG / sampler.
// Runs automatically when a different model is picked, and from the 🎯 Best for Model button.
public partial class ImageGenWindow
{
    // ── Matching helper files ───────────────────────────────────────────────

    /// <summary>
    /// When a diffusion-only model is picked, chooses the VAE and text encoders its family uses from
    /// what's in the folders (only where the current choice doesn't fit), and clears encoder slots the
    /// family doesn't use, so a leftover T5 or CLIP from another model isn't handed to the engine.
    /// Returns a short "Matched ..." line for the status, or null when nothing changed.
    /// </summary>
    private string? AutoPickCompanions(string modelPath)
    {
        var info = _imgGen.InspectModel(modelPath);
        if (!info.IsDiffusionOnly || info.Arch is ModelArch.Unknown or ModelArch.UnknownDiffusionOnly) return null;
        var model = Path.GetFileName(modelPath).ToLowerInvariant();
        bool Has(string item, params string[] parts) => parts.Any(p => item.Contains(p, StringComparison.OrdinalIgnoreCase));
        bool Qwen3Size(string item, string size) =>
            Has(item, "qwen3") || Has(item, "qwen_3") ? Has(item, size) : false;

        int VaeScore(string v) => info.Arch switch
        {
            ModelArch.Flux2        => Has(v, "flux2", "flux.2", "flux_2") ? 10 : 0,
            ModelArch.Flux or ModelArch.ZImage
                                   => v.Equals("ae.safetensors", StringComparison.OrdinalIgnoreCase) || v.StartsWith("ae.", StringComparison.OrdinalIgnoreCase) ? 10
                                    : Has(v, "flux2", "flux.2", "wan", "qwen") ? 0 : Has(v, "flux", "z_image", "zimage") ? 8 : 0,
            ModelArch.QwenImage    => Has(v, "qwen") ? 10 : 0,
            ModelArch.CrossAttnDiT => Has(v, "wan2.1", "wan_2.1", "wan21") ? 10 : Has(v, "wan") && !Has(v, "2.2", "2_2") ? 6 : 0,
            ModelArch.Sd3          => Has(v, "sd3") ? 10 : 0,
            _ => 0,
        };
        int LlmScore(string l) => info.Arch switch
        {
            ModelArch.Flux2 when Has(model, "9b") => Qwen3Size(l, "8b") ? 10 : 0,
            ModelArch.Flux2 when Has(model, "klein") => Qwen3Size(l, "4b") ? 10 : 0,
            ModelArch.Flux2        => Has(l, "mistral") ? 10 : 0,
            ModelArch.ZImage or ModelArch.CrossAttnDiT => Qwen3Size(l, "4b") ? 10 : Has(l, "qwen3", "qwen_3") ? 5 : 0,
            ModelArch.QwenImage    => Has(l, "qwen2.5", "qwen_2.5", "qwen25", "2.5-vl", "2.5_vl") ? 10 : 0,
            _ => 0,
        };
        static int ClipL(string c) => c.Contains("clip_l", StringComparison.OrdinalIgnoreCase) || c.Contains("clip-l", StringComparison.OrdinalIgnoreCase) || c.StartsWith("clipl", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
        static int ClipG(string c) => c.Contains("clip_g", StringComparison.OrdinalIgnoreCase) || c.Contains("clip-g", StringComparison.OrdinalIgnoreCase) || c.StartsWith("clipg", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
        static int T5(string c) => c.Contains("umt5", StringComparison.OrdinalIgnoreCase) ? 0 : c.Contains("t5", StringComparison.OrdinalIgnoreCase) ? 10 : 0;

        var changed = new List<string>();
        void Pick(ComboBox combo, bool needed, Func<string, int> score, string noneItem)
        {
            var items = combo.Items.Cast<object?>().OfType<string>().Where(i => i != noneItem).ToList();
            var current = combo.SelectedItem as string;
            if (!needed)
            {
                if (current is not null && current != noneItem && combo.Items.Contains(noneItem))
                {
                    combo.SelectedItem = noneItem;   // its handler saves the choice and updates the engine paths
                }
                return;
            }
            if (current is not null && current != noneItem && score(current) > 0) return;   // already a good match
            var best = items.Select(i => (Item: i, Score: score(i))).Where(x => x.Score > 0)
                            .OrderByDescending(x => x.Score).Select(x => x.Item).FirstOrDefault();
            if (best is null || best == current) return;
            combo.SelectedItem = best;
            changed.Add(Path.GetFileNameWithoutExtension(best));
        }

        Pick(VaeCombo, info.NeedsVae, VaeScore, "None (built-in)");
        Pick(LlmCombo, info.NeedsLlm, LlmScore, "None");
        Pick(ClipLCombo, info.NeedsClipL, ClipL, "None");
        Pick(ClipGCombo, info.NeedsClipG, ClipG, "None");
        Pick(T5Combo, info.NeedsT5, T5, "None");
        return changed.Count > 0 ? $"Matched helper files: {string.Join(", ", changed)}." : null;
    }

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

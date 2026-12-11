using System;

namespace TalkBuddy.Services;

/// <summary>Good starting settings for one model family.</summary>
public sealed record ImageRecipe(
    string Family,     // shown to the user, e.g. "SDXL"
    int    LongSide,   // native resolution (longer side)
    int    Steps,
    double Cfg,
    string Sampler,    // one of ImageGenService.SamplerNames
    bool   Karras);

/// <summary>
/// "Smart defaults": each model family has a sweet spot (resolution, steps, CFG, sampler), and
/// using another family's settings is the most common cause of bad images (e.g. SDXL at 512px,
/// or FLUX at CFG 7). The family comes from the model's tensor layout (ModelInspector); a few
/// speed-distilled variants (Turbo/Lightning/Schnell/LCM) are only recognisable by name.
/// </summary>
public static class ImageRecipes
{
    /// <summary>Recommended settings for a model, or null when the family isn't known well enough.</summary>
    public static ImageRecipe? For(ModelArchInfo arch, string fileName)
    {
        bool Named(string s) => fileName.Contains(s, StringComparison.OrdinalIgnoreCase);
        bool fast = Named("turbo") || Named("lightning") || Named("hyper") || Named("schnell");

        return arch.Arch switch
        {
            ModelArch.AllInOne when Named("lcm")
                => new("LCM", arch.IsSdxl ? 1024 : 512, 6, 1.5, "LCM", false),
            ModelArch.AllInOne when arch.IsSdxl && fast
                => new("SDXL Turbo/Lightning", 1024, 6, 2.0, "Euler a", false),
            // NoobAI v-pred's card: Euler only ("other samplers will not work properly"), CFG 4 to 5, 28 to 35 steps
            ModelArch.AllInOne when arch.IsSdxl && arch.VPrediction
                => new("NoobAI v-pred", 1024, 28, 4.5, "Euler", false),
            // Pony V6's card: Euler a, 25 steps (its clip skip 2 is what the engine does for SDXL anyway)
            ModelArch.AllInOne when arch.IsSdxl && arch.Style == PromptStyles.Pony
                => new("Pony", 1024, 25, 7.0, "Euler a", false),
            // Illustrious: Euler a, 20 to 28 steps, CFG 5 to 7.5; NoobAI (eps): CFG 5 to 6, 25 to 30 steps
            ModelArch.AllInOne when arch.IsSdxl && arch.Style == PromptStyles.Illustrious
                => new("Illustrious", 1024, 28, 5.5, "Euler a", false),
            ModelArch.AllInOne when arch.IsSdxl
                => new("SDXL", 1024, 30, 6.0, "DPM++ 2M", true),
            ModelArch.AllInOne
                => new("SD 1.5", 512, 25, 7.0, "DPM++ 2M", true),
            ModelArch.Flux when Named("schnell")
                => new("FLUX Schnell", 1024, 4, 1.0, "Euler", false),
            ModelArch.Flux
                => new("FLUX", 1024, 24, 1.0, "Euler", false),
            ModelArch.Flux2 when Named("base")
                => new("FLUX.2 klein base", 1024, 28, 4.0, "Euler", false),
            ModelArch.Flux2 when Named("klein")
                => new("FLUX.2 klein", 1024, 4, 1.0, "Euler", false),
            ModelArch.Flux2
                => new("FLUX.2", 1024, 28, 1.0, "Euler", false),
            ModelArch.Sd3
                => new("SD3", 1024, 28, 4.5, "Euler", false),
            ModelArch.ZImage when fast
                => new("Z-Image Turbo", 1024, 9, 1.0, "Euler", false),
            ModelArch.ZImage
                => new("Z-Image", 1024, 28, 4.0, "Euler", false),
            ModelArch.QwenImage
                => new("Qwen-Image", 1024, 25, 2.5, "Euler", false),
            // Anima: the engine's recipe anima.json (20 steps, CFG 4); its docs give Turbo CFG 1 and 8 to 12 steps
            ModelArch.Anima when fast
                => new("Anima Turbo", 1024, 10, 1.0, "Euler", false),
            ModelArch.Anima
                => new("Anima", 1024, 20, 4.0, "Euler", false),
            // Krea 2 and MOSS-Image: the engine's own recipes (examples/server/recipes/krea2-*.json, moss-image-*.json);
            // the engine sets their flow shift itself (1.15 and 5)
            ModelArch.Krea2 when fast
                => new("Krea 2 Turbo", 1024, 8, 1.0, "Euler", false),
            ModelArch.Krea2
                => new("Krea 2", 1024, 20, 3.5, "Euler", false),
            ModelArch.Moss
                => new("MOSS-Image", 1024, 20, 3.0, "Euler", false),
            _ => null,
        };
    }

    /// <summary>Keeps the current shape but sets the longer side to <paramref name="longSide"/> (multiples of 16).</summary>
    public static (int Width, int Height) ScaleToLongSide(int width, int height, int longSide)
    {
        if (width <= 0 || height <= 0) return (longSide, longSide);
        double s = longSide / (double)Math.Max(width, height);
        static int R16(double v) => Math.Max(256, (int)Math.Round(v / 16.0) * 16);
        return (R16(width * s), R16(height * s));
    }
}

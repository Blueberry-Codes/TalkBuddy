using System;

namespace TalkBuddy.Services;

/// <summary>Good starting settings for one model family.</summary>
public sealed record ImageRecipe(
    string Family,     // shown to the user, e.g. "SDXL"
    int    LongSide,   // native resolution (longer side)
    int    Steps,
    double Cfg,
    string Sampler,    // one of ImageGenService.SamplerNames
    bool   Karras)
{
    /// <summary>
    /// The noise schedule a step-distilled model was made with (the engine's <c>custom_sigmas</c>, ending in 0), sent
    /// when the person keeps the recipe's step count. Null for models that use the engine's own schedule.
    /// </summary>
    public double[]? Sigmas { get; init; }

    /// <summary>The engine scheduler the family wants (e.g. "logit_normal" for Ideogram 4.6), or null for the engine's choice.</summary>
    public string? Scheduler { get; init; }

    /// <summary>Width and height must be multiples of this (Qwen-Image 2.1 and the H3 models: 32).</summary>
    public int SizeMultiple { get; init; } = 8;

    /// <summary>Sampler settings the engine takes at start (<c>--extra-sample-args</c>), e.g. HiDream-O1 Dev's LCM noise.</summary>
    public string ExtraSampleArgs { get; init; } = "";

    /// <summary>Made only to edit a picture (Fibo 2.0 Edit Turbo): it needs one, so Create can't paint with it.</summary>
    public bool EditOnly { get; init; }

    /// <summary>Distilled to its step count: other counts lose the schedule it was made with.</summary>
    public bool FixedSteps => Sigmas is not null;
}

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
            // FLUX.3 Klein: the engine's recipes flux3-klein.json and flux3-klein-base.json (read 2026-12-11)
            ModelArch.Flux3 when arch.Undistilled
                => new("FLUX.3 Klein Base", 1024, 20, 4.0, "Euler", false) { SizeMultiple = 16 },
            ModelArch.Flux3
                => new("FLUX.3 Klein", 1024, 16, 1.0, "Euler", false) { SizeMultiple = 16 },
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
            // Fibo 2.0: the engine's recipes fibo2-dev.json and fibo2-edit-turbo.json (read 2026-12-11). Dev and Edit Turbo
            // are built the same, so only the name tells them apart; Edit Turbo only edits.
            ModelArch.Fibo2 when Named("turbo")
                => new("Fibo 2.0 Edit Turbo", 1024, 4, 1.0, "Euler", false) { SizeMultiple = 16, EditOnly = true },
            ModelArch.Fibo2
                => new("Fibo 2.0 Dev", 1024, 20, 5.0, "Euler", false) { SizeMultiple = 16 },
            // Ming-Image (0.1 and 0.2 Design): the engine's recipe ming-image.json (read 2026-12-11)
            ModelArch.MingImage
                => new("Ming-Image", 1024, 12, 1.0, "Euler", false) { SizeMultiple = 16 },
            // The newer families: the engine's own recipes (examples/server/recipes/*.json, read 2026-12-10) and docs.
            // Qwen-Image 2.1 Turbo is the same layout as 2.1, so only its name says so; its 8 steps follow a fixed schedule.
            ModelArch.QwenImage21 when fast
                => new("Qwen-Image 2.1 Turbo", 1024, 8, 1.0, "Euler", false)
                   { Sigmas = [1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0.0], SizeMultiple = 32 },
            ModelArch.QwenImage21
                => new("Qwen-Image 2.1", 1024, 20, 1.0, "Euler", false) { SizeMultiple = 32 },
            ModelArch.Ideogram46
                => new("Ideogram 4.6", 1024, 12, 1.0, "Euler", false) { Scheduler = "logit_normal", SizeMultiple = 16 },
            ModelArch.Ideogram4
                => new("Ideogram 4", 1024, 20, 7.0, "Euler", false) { SizeMultiple = 16 },
            // HiDream-O1 Dev: LCM with the noise settings its docs give (Euler leaves white speckles, LCM's own settings
            // come out nearly flat); the full model: Euler, 50 steps, CFG 5. It paints in pixels, so any size works.
            ModelArch.HiDreamO1 when Named("dev")
                => new("HiDream-O1 Dev", 1024, 28, 1.0, "LCM", false)
                   { ExtraSampleArgs = "noise_scale_start=7.5,noise_scale_end=7.5,noise_clip_std=2.5" },
            ModelArch.HiDreamO1
                => new("HiDream-O1", 1024, 50, 5.0, "Euler", false),
            ModelArch.MiniMaxH3Image
                => new("MiniMax H3 Image", 1024, 6, 1.0, "Euler", false)
                   { Sigmas = [1.0, 0.9675236940383911, 0.8875485062599182, 0.75, 0.5327739119529724, 0.23200887441635132, 0.0], SizeMultiple = 32 },
            ModelArch.PH3Image
                => new("P-H3 Image", 1024, 8, 1.0, "Euler", false)
                   { Sigmas = [1.0, 0.984753, 0.967905, 0.951688, 0.925372, 0.881923, 0.810083, 0.528718, 0.0], SizeMultiple = 32 },
            _ => null,
        };
    }

    /// <summary>Rounds a size to the family's multiple (never below one step of it).</summary>
    public static int Fit(int size, int multiple) =>
        multiple <= 1 ? size : Math.Max(multiple, (int)Math.Round(size / (double)multiple) * multiple);

    /// <summary>Keeps the current shape but sets the longer side to <paramref name="longSide"/> (multiples of 16).</summary>
    public static (int Width, int Height) ScaleToLongSide(int width, int height, int longSide)
    {
        if (width <= 0 || height <= 0) return (longSide, longSide);
        double s = longSide / (double)Math.Max(width, height);
        static int R16(double v) => Math.Max(256, (int)Math.Round(v / 16.0) * 16);
        return (R16(width * s), R16(height * s));
    }
}

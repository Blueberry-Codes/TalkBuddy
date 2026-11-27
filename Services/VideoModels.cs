using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Video models for "Bring to life" and the Video Studio, and the helper files each one needs.
/// Video models live in their own folder (<see cref="AppSettings.VideoModelsFolder"/>, or a "Video"
/// folder next to the picture models); their text encoder and VAE come from the same folders the
/// Lightbox uses. TalkBuddy knows the Wan family (2.1 and 2.2), tested with Wan 2.2 TI2V 5B on an RTX 5070.
/// </summary>
public static class VideoModels
{
    /// <summary>The folder video models are read from.</summary>
    public static string Folder(AppSettings s)
    {
        if (!string.IsNullOrWhiteSpace(s.VideoModelsFolder)) return s.VideoModelsFolder;
        if (string.IsNullOrWhiteSpace(s.ImageModelsFolder)) return "";
        var parent = Path.GetDirectoryName(Path.GetFullPath(s.ImageModelsFolder.TrimEnd('\\', '/')));
        return parent is null ? "" : Path.Combine(parent, "Video");
    }

    /// <summary>Video model files (GGUF or safetensors) in the video folder, by name.</summary>
    public static IReadOnlyList<string> Find(AppSettings s)
    {
        var folder = Folder(s);
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return [];
            return Directory.GetFiles(folder)
                .Where(f => f.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return []; }
    }

    /// <summary>What a video model needs, and the files found for it (Bring to life).</summary>
    public sealed record Plan(string ModelPath, string Family, string Vae, string TextEncoder,
        int FrameStep, double Fps, int LongSide, int Steps, double Cfg, double FlowShift, string Missing)
    {
        public bool Ready => Missing.Length == 0;
        /// <summary>Download ids for the missing files, for the online helper's Get it.</summary>
        public IReadOnlyList<string> MissingIds { get; init; } = [];
    }

    public static bool IsWan(string path) => Path.GetFileName(path).Contains("wan", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Works out the helper files and settings for a video model, or null when TalkBuddy doesn't know
    /// the family yet. <see cref="Plan.Missing"/> names anything that still has to be downloaded.
    /// </summary>
    public static Plan? PlanFor(string modelPath, AppSettings s)
    {
        if (!IsWan(modelPath)) return null;
        var name = Path.GetFileName(modelPath);
        bool ti2v5b = name.Contains("ti2v", StringComparison.OrdinalIgnoreCase) || name.Contains("5b", StringComparison.OrdinalIgnoreCase);

        // Wan 2.2 TI2V 5B has its own VAE; every other Wan model uses the Wan 2.1 VAE.
        var vae = ti2v5b ? FindVae22(s) : FindVae21(s);
        var te = FindTextEncoder(s);

        var missing = new List<string>();
        var ids = new List<string>();
        if (vae.Length == 0) { missing.Add(ti2v5b ? "the Wan 2.2 VAE (wan2.2_vae.safetensors)" : "the Wan 2.1 VAE (wan_2.1_vae.safetensors)"); ids.Add(ti2v5b ? "vae-wan22" : "vae-wan21"); }
        if (te.Length == 0) { missing.Add("the UMT5-XXL text encoder (for example umt5-xxl-encoder-Q8_0.gguf)"); ids.Add("umt5"); }

        return new Plan(modelPath, ti2v5b ? "Wan 2.2 TI2V 5B" : "Wan", vae, te,
            FrameStep: 4, Fps: 16, LongSide: ti2v5b ? 704 : 832, Steps: 20, Cfg: ti2v5b ? 6.0 : 5.0, FlowShift: 3.0,
            Missing: string.Join(" and ", missing)) { MissingIds = ids };
    }

    /// <summary>Frames for a clip of about <paramref name="seconds"/>, aligned to the model's 4n+1 rule.</summary>
    public static int FramesFor(double seconds, Plan plan) => FramesFor(seconds, plan.Fps, plan.FrameStep);

    /// <summary>Frames for a clip of about <paramref name="seconds"/> at <paramref name="fps"/>, as 4n+1.</summary>
    public static int FramesFor(double seconds, double fps = 16, int frameStep = 4)
    {
        int raw = (int)Math.Round(seconds * fps);
        int n = (int)Math.Ceiling((raw - 1) / (double)frameStep);
        return Math.Max(frameStep + 1, n * frameStep + 1);
    }

    /// <summary>Output size keeping the picture's shape, longer side <paramref name="longSide"/>, multiples of 32.</summary>
    public static (int Width, int Height) SizeFor(int srcW, int srcH, int longSide)
    {
        if (srcW <= 0 || srcH <= 0) return (longSide, longSide);
        double k = longSide / (double)Math.Max(srcW, srcH);
        static int R32(double v) => Math.Max(256, (int)Math.Round(v / 32.0) * 32);
        return (R32(srcW * k), R32(srcH * k));
    }

    // ══ Video Studio ════════════════════════════════════════════════════════

    /// <summary>What a video model can make.</summary>
    [Flags]
    public enum Ability { None = 0, Describe = 1, FromPicture = 2, FirstLast = 4 }

    /// <summary>
    /// One video model as the Video Studio offers it. <see cref="Dim"/> is the model's width inside
    /// (1536, 3072 or 5120): a style (LoRA) only fits a model of the same width.
    /// Wan 2.2's 14B models come as two files (high and low noise); <see cref="HighNoisePath"/> is the first.
    /// </summary>
    public sealed record Model(string Path, string Name, Ability Abilities, int Dim, string HighNoisePath,
        bool NeedsClipVision, bool Tested)
    {
        public bool Can(Ability a) => (Abilities & a) == a;
        public string FileName => System.IO.Path.GetFileName(Path);
    }

    private static bool Has(string name, params string[] parts) =>
        parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>The Wan models in the video folder, with Wan 2.2 14B high/low noise pairs joined into one.</summary>
    public static IReadOnlyList<Model> Catalog(AppSettings s)
    {
        var files = Find(s).Where(IsWan).ToList();
        var list = new List<Model>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            if (used.Contains(path)) continue;
            var name = Path.GetFileName(path);
            bool wan22 = Has(name, "2.2", "2_2", "wan22");
            bool high = Has(name, "high_noise", "high-noise", "highnoise", "_high", "-high", "_HN");
            bool low = Has(name, "low_noise", "low-noise", "lownoise", "_low", "-low", "_LN");

            if (Has(name, "ti2v") || (wan22 && Has(name, "5b")))
            {
                // Wan 2.2 TI2V 5B: words or a picture to video in one small model (tested on an RTX 5070)
                list.Add(new Model(path, "Wan 2.2 5B", FiveBAbilities, 3072, "", false, true));
            }
            else if (wan22 && (high || low))
            {
                // Wan 2.2 A14B: a high noise and a low noise half that work as one model
                var key = PairKey(name);
                var partner = files.FirstOrDefault(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase)
                                                        && PairKey(Path.GetFileName(f)) == key);
                if (partner is null) continue;   // half a model can't run
                used.Add(partner);
                var lowPath = low ? path : partner;
                var highPath = low ? partner : path;
                var abilities = Has(name, "i2v") ? Ability.FromPicture | Ability.FirstLast : Ability.Describe;
                list.Add(new Model(lowPath, Has(name, "i2v") ? "Wan 2.2 14B (picture to video)" : "Wan 2.2 14B",
                    abilities, 5120, highPath, false, false));
            }
            else if (Has(name, "flf2v"))
                list.Add(new Model(path, "Wan 2.1 14B first and last", Ability.FirstLast, 5120, "", true, false));
            else if (Has(name, "i2v"))
                list.Add(new Model(path, "Wan 2.1 14B (picture to video)", Ability.FromPicture, 5120, "", true, false));
            else if (Has(name, "1.3b", "1_3b", "1-3b"))
                list.Add(new Model(path, "Wan 2.1 1.3B", Ability.Describe, 1536, "", false, false));
            else if (Has(name, "14b") || Has(name, "t2v"))
                list.Add(new Model(path, "Wan 2.1 14B", Ability.Describe, 5120, "", false, false));
        }
        return list;
    }

    /// <summary>
    /// What Wan 2.2 TI2V 5B can make. Not first and last: tried on the engine 2026-11-25, it keeps
    /// animating the first picture and jumps to the last one on the final frame (it wasn't trained
    /// for an end picture), so that tab asks for a model made for it.
    /// </summary>
    public const Ability FiveBAbilities = Ability.Describe | Ability.FromPicture;

    // "wan2.2_i2v_high_noise_14B_Q4_K_M" and "wan2.2_i2v_low_noise_14B_Q4_K_M" share a key
    private static string PairKey(string name) =>
        Regex.Replace(Path.GetFileNameWithoutExtension(name).ToLowerInvariant(), @"[_\-.]?(high|low)[_\-]?noise|[_\-](high|low)(?=[_\-.]|$)|[_\-](hn|ln)(?=[_\-.]|$)", "");

    /// <summary>
    /// The model for a kind of clip: the one used last time if it can, else a tested one, else any.
    /// Null when no model in the folder can make that kind.
    /// </summary>
    public static Model? Pick(IReadOnlyList<Model> models, Ability need, string? lastName)
    {
        var able = models.Where(m => m.Can(need)).ToList();
        return able.FirstOrDefault(m => string.Equals(m.FileName, lastName, StringComparison.OrdinalIgnoreCase))
               ?? able.FirstOrDefault(m => m.Tested) ?? able.FirstOrDefault();
    }

    /// <summary>The files a model needs, found in TalkBuddy's folders, and what's still missing.</summary>
    public sealed record Setup(Model Model, string Vae, string TextEncoder, string ClipVision, string Missing)
    {
        public bool Ready => Missing.Length == 0;
        /// <summary>Download ids for the missing files, for the online helper's Get it.</summary>
        public IReadOnlyList<string> MissingIds { get; init; } = [];
        public PictureModelFiles Files(string loraFolder) => new(Model.Path, DiffusionOnly: true, Vae: Vae, T5xxl: TextEncoder,
            LoraFolder: loraFolder, ClipVision: ClipVision, HighNoiseModel: Model.HighNoisePath);
    }

    public static Setup SetupFor(Model m, AppSettings s)
    {
        bool fiveB = m.Dim == 3072;
        var vae = fiveB ? FindVae22(s) : FindVae21(s);
        var te = FindTextEncoder(s);
        var clip = m.NeedsClipVision ? FindClipVision(s) : "";
        var missing = new List<string>();
        var ids = new List<string>();
        if (vae.Length == 0) { missing.Add(fiveB ? "the Wan 2.2 VAE (wan2.2_vae.safetensors)" : "the Wan 2.1 VAE (wan_2.1_vae.safetensors)"); ids.Add(fiveB ? "vae-wan22" : "vae-wan21"); }
        if (te.Length == 0) { missing.Add("the UMT5-XXL text encoder (for example umt5-xxl-encoder-Q8_0.gguf)"); ids.Add("umt5"); }
        if (m.NeedsClipVision && clip.Length == 0) { missing.Add("the CLIP vision encoder (clip_vision_h.safetensors)"); ids.Add("clip-vision-h"); }
        return new Setup(m, vae, te, clip, string.Join(" and ", missing)) { MissingIds = ids };
    }

    // Helper files are found by what they are inside (PartDetective), so a renamed file still counts;
    // files that can't be read fall back to their names. The Qwen-Image VAE is the Wan 2.1 VAE's twin,
    // so a Wan-named one is preferred.
    private static string FindVae22(AppSettings s) => PartDetective.BestIn(s.VaeModelsFolder,
        (p, _) => p.Known ? (p.Role == PartRole.Vae && p.Vae == VaeFamily.Wan22 ? Fit.Right : Fit.Wrong) : Fit.Unsure,
        n => Has(n, "wan2.2", "wan_2.2", "wan22") && Has(n, "vae"));
    private static string FindVae21(AppSettings s) => PartDetective.BestIn(s.VaeModelsFolder,
        (p, n) => PartDetective.VaeFit(VaeFamily.Wan21, forQwenImage: false, forSd3: false, p, n),
        n => Has(n, "wan2.1", "wan_2.1", "wan21") && Has(n, "vae"));
    private static string FindTextEncoder(AppSettings s) => PartDetective.BestIn(s.TextEncodersFolder,
        (p, _) => p.Known ? (p.Text == TextFamily.Umt5 ? Fit.Right : Fit.Wrong) : Fit.Unsure,
        n => Has(n, "umt5"));
    private static string FindClipVision(AppSettings s)
    {
        static Fit IsClipVision(PartInfo p, string _) => p.Known ? (p.Role == PartRole.ClipVision ? Fit.Right : Fit.Wrong) : Fit.Unsure;
        static bool Named(string n) => Has(n, "clip_vision", "clip-vision", "clipvision");
        var found = PartDetective.BestIn(s.TextEncodersFolder, IsClipVision, Named);
        return found.Length > 0 ? found : PartDetective.BestIn(s.VaeModelsFolder, IsClipVision, Named);
    }

    // ── Shapes and sizes ────────────────────────────────────────────────────

    /// <summary>One size of a shape: pixels, a plain name and what it's good for.</summary>
    public sealed record Size(int Width, int Height, string Name, string Note);

    /// <summary>A shape (Wide, Tall...) with three sizes: small, standard and the biggest.</summary>
    public sealed record Shape(string Id, string Label, string Ratio, IReadOnlyList<Size> Sizes)
    {
        /// <summary>Width over height (all three sizes share it closely).</summary>
        public double Aspect => Sizes[1].Width / (double)Sizes[1].Height;
    }

    /// <summary>
    /// The shapes the studio offers. Every size is a multiple of 32, as the engine wants.
    /// HD wide/tall is 720p, Wan 2.2 5B's own size.
    /// </summary>
    public static readonly IReadOnlyList<Shape> Shapes =
    [
        new("wide", "Wide", "16:9", [new(640, 352, "Small", "quickest"), new(832, 480, "Standard", "a good balance"), new(1280, 704, "HD (720p)", "sharpest; the model's own size")]),
        new("tall", "Tall", "9:16", [new(352, 640, "Small", "quickest"), new(480, 832, "Standard", "a good balance"), new(704, 1280, "HD (720p)", "sharpest; the model's own size")]),
        new("square", "Square", "1:1", [new(512, 512, "Small", "quickest"), new(704, 704, "Standard", "a good balance"), new(960, 960, "Large", "sharpest, slowest")]),
        new("classic", "Classic", "4:3", [new(640, 480, "Small", "quickest"), new(896, 672, "Standard", "a good balance"), new(1024, 768, "Large", "sharpest, slowest")]),
        new("cinema", "Cinema", "21:9", [new(768, 320, "Small", "quickest"), new(1024, 448, "Standard", "a good balance"), new(1408, 608, "Large", "sharpest, slowest")]),
    ];

    public static Shape ShapeById(string? id) => Shapes.FirstOrDefault(s => s.Id == id) ?? Shapes[0];

    /// <summary>The shape closest to a picture's proportions (pictures decide the shape outside Describe).</summary>
    public static Shape ShapeFor(int width, int height)
    {
        if (width <= 0 || height <= 0) return Shapes[0];
        double a = width / (double)height;
        return Shapes.OrderBy(s => Math.Abs(Math.Log(s.Aspect / a))).First();
    }

    /// <summary>
    /// Roughly how many minutes a clip takes on an RTX 5070-class card (12 GB). Fitted to Wan 2.2 5B
    /// runs on 2026-11-25: 832x480 17 frames 12 steps 32 s; 1280x704 17/12 57 s; 704x704 33/20 92 s;
    /// 832x480 49/20 106 s; 832x480 81/12 157 s; 1280x704 49/12 340 s (peak 10.5 GB).
    /// Painting grows with steps and with pixels times latent frames (a bit faster than linearly);
    /// developing the frames grows with length. Past about 9 million pixel-frames the card runs
    /// short of memory and everything slows sharply (the 1280x704 3 s run took twice the trend).
    /// The 14B models paint about three times slower.
    /// </summary>
    public static double EstimateMinutes(int width, int height, int frames, int steps, Model? model)
    {
        double latentFrames = (frames - 1) / 4.0 + 1;
        double tokens = width * (double)height / 1e6 * latentFrames;        // millions
        double painting = steps * 0.58 * Math.Pow(tokens / 2.0, 1.23);
        if (model is { Dim: 5120 }) painting *= 3;
        double developing = 3.1 * latentFrames + 4.4 * tokens;
        double crowded = 1 + Math.Max(0, tokens - 9) * 0.42;
        return (5 + painting + developing) * crowded / 60.0;
    }

    /// <summary>True for clips big enough that the card runs short of memory (they still work, slowly).</summary>
    public static bool IsHeavy(int width, int height, int frames) =>
        width * (double)height / 1e6 * ((frames - 1) / 4.0 + 1) > 9;

    /// <summary>"about 2 minutes", "about 30 seconds".</summary>
    public static string FormatEstimate(double minutes)
    {
        if (minutes < 0.9) return $"about {Math.Max(10, (int)Math.Round(minutes * 60 / 10) * 10)} seconds";
        double r = minutes >= 10 ? Math.Round(minutes) : Math.Round(minutes * 2) / 2;
        return r == 1 ? "about 1 minute" : $"about {r:0.#} minutes";
    }
}

/// <summary>What was used to make a video take. Saved as "{clip}.recipe.json" beside the clip.</summary>
public sealed record VideoRecipe(
    string Mode, string Prompt, string NegativePrompt, string Model, long Seed,
    int Width, int Height, int Frames, double Fps, int Steps, double Cfg,
    IReadOnlyList<VideoStyleUse> Styles, string? StartPicture, string? EndPicture, string? ContinuesClip,
    DateTime Created);

/// <summary>A style (LoRA) used on a take, by file name, with its strength.</summary>
public sealed record VideoStyleUse(string File, string Name, double Strength);

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Video models for the Video Studio, and the helper files each one needs.
/// Video models live in their own folder (<see cref="AppSettings.VideoModelsFolder"/>, or a "Video"
/// folder next to the picture models); their text encoder and VAE come from the same folders the
/// Lightbox uses. TalkBuddy knows the Wan family (2.1 and 2.2, tested with Wan 2.2 TI2V 5B on an RTX 5070), and
/// LTX-2.3/2.5, HunyuanVideo 1.5 and LingBot-Video from their files' insides (not tried with TalkBuddy yet).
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

    /// <summary>What a Wan video model needs, and the files found for it.</summary>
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
    /// How a family of video models films: its frame rate, its frame rule (clips are n × <see cref="FrameStep"/> + 1
    /// frames long, the VAE's time compression) and the flow shift it wants (0 lets the engine choose).
    /// </summary>
    public sealed record Family(string Id, string Label, double Fps, int FrameStep, double FlowShift);

    public static readonly Family WanFamily = new("wan", "Wan", 16, 4, 3.0);
    public static readonly Family Ltx2Family = new("ltx2", "LTX-2", 24, 8, 0);
    public static readonly Family HunyuanFamily = new("hunyuan15", "HunyuanVideo 1.5", 24, 4, 0);
    public static readonly Family LingBotFamily = new("lingbot", "LingBot-Video", 16, 4, 0);

    /// <summary>The engine slot a helper file goes into.</summary>
    public enum NeedSlot { Vae, TextEncoder, Llm, ClipVision, Connectors }

    /// <summary>
    /// One helper file a video model needs: how to tell it by its insides (<paramref name="Fits"/>, given what the
    /// file is and its name) and, for files that can't be read, by its name; how to name it when it's missing;
    /// and the online helper's download id (null when it can't fetch it, for example a sign-in-only file).
    /// </summary>
    public sealed record Need(NeedSlot Slot, string Describe, string? DownloadId, Func<PartInfo, string, Fit> Fits, Func<string, bool> NameMatch);

    /// <summary>
    /// One video model as the Video Studio offers it. <see cref="Dim"/> is the model's width inside
    /// (Wan: 1536, 3072 or 5120); a Wan style (LoRA) only fits a Wan model of the same width.
    /// Wan 2.2's 14B models come as two files (high and low noise); <see cref="HighNoisePath"/> is the first.
    /// </summary>
    public sealed record Model(string Path, string Name, Ability Abilities, int Dim, string HighNoisePath,
        bool NeedsClipVision, bool Tested)
    {
        public Family Family { get; init; } = WanFamily;
        /// <summary>Guidance (CFG) when no speed-up style is used.</summary>
        public double Cfg { get; init; } = 5.0;
        /// <summary>Steps for Balanced (Quick and Best scale it), or the steps a quick-by-design model always uses.</summary>
        public int Steps { get; init; } = 20;
        /// <summary>A distilled model: made for <see cref="Steps"/> steps, so the quality choice doesn't apply.</summary>
        public bool FixedSteps { get; init; }
        /// <summary>How many times longer than Wan 2.2 5B it paints (for the time estimate).</summary>
        public double Speed { get; init; } = 1;
        /// <summary>How long its VAE takes to develop the frames, as a share of Wan 2.2 5B's (for the time estimate).</summary>
        public double Developing { get; init; } = 1;
        /// <summary>The helper files it needs.</summary>
        public IReadOnlyList<Need> Needs { get; init; } = [];
        /// <summary>A short extra line for the model list ("" for none).</summary>
        public string Note { get; init; } = "";
        /// <summary>The engine's sampler for it ("lcm" for FastWan).</summary>
        public string SampleMethod { get; init; } = "euler";
        /// <summary>The noise schedule a distilled model was made with (sent instead of a flow shift), or null.</summary>
        public double[]? Sigmas { get; init; }
        /// <summary>This model's own flow shift when it differs from its family's (0 = the family's).</summary>
        public double OwnFlowShift { get; init; }
        /// <summary>The flow shift to ask the engine for (0 lets the engine choose).</summary>
        public double FlowShift => OwnFlowShift > 0 ? OwnFlowShift : Family.FlowShift;

        public bool Can(Ability a) => (Abilities & a) == a;
        public string FileName => System.IO.Path.GetFileName(Path);
        public bool IsWan => Family == WanFamily;
        /// <summary>LTX-2.3 makes a soundtrack with the picture (it needs its sound VAE, <see cref="LtxSound"/>, to turn it into sound).</summary>
        public bool MakesSound { get; init; }
    }

    private static bool Has(string name, params string[] parts) =>
        parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>The video models in the folder, and the files there TalkBuddy can't film with (with why).</summary>
    public sealed record Survey(IReadOnlyList<Model> Models, IReadOnlyList<(string File, string Why)> Unusable);

    /// <summary>The video models in the video folder, with Wan 2.2 14B high/low noise pairs joined into one.</summary>
    public static IReadOnlyList<Model> Catalog(AppSettings s) => Look(s).Models;

    /// <summary>
    /// Looks at every file in the video folder. Each is recognised by its insides (<see cref="ModelHeader"/>):
    /// Wan by its input layer (width = size, channels = words / picture / 5B, CLIP vision and first-and-last
    /// layers), LTX-2, HunyuanVideo 1.5 and LingBot by their own layers. Only Wan 2.2's 14B halves are told
    /// apart by name (high and low noise are built the same). Files that can't be read keep the old name rules.
    /// </summary>
    public static Survey Look(AppSettings s)
    {
        var files = Find(s);
        var list = new List<Model>();
        var unusable = new List<(string, string)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            if (used.Contains(path)) continue;
            var name = Path.GetFileName(path);
            var header = ModelHeader.Read(path);
            if (header is not null && !PartDetective.IsWan(header))
            {
                var (model, why) = OtherFamily(path, header, name);
                if (model is not null) list.Add(model); else unusable.Add((name, why));
                continue;
            }
            if (header is null && !IsWan(path)) { unusable.Add((name, "TalkBuddy couldn't read it as a video model")); continue; }

            var wan = header is null ? null : WanLayout.Of(header);
            bool wan22 = Has(name, "2.2", "2_2", "wan22");
            bool high = Has(name, "high_noise", "high-noise", "highnoise", "_high", "-high", "_HN");
            bool low = Has(name, "low_noise", "low-noise", "lownoise", "_low", "-low", "_LN");

            if (wan is { Vace: true }) { unusable.Add((name, "a Wan VACE model (guided video). TalkBuddy can't film with this kind yet")); continue; }
            if (wan is { SpeechToVideo: true }) { unusable.Add((name, "Wan 2.2 S2V (speech to video). TalkBuddy can't film with this kind yet")); continue; }

            // The engine reads Diffusers' layer names only for Wan 2.2 5B (added for FastWan, before build 1206)
            if (wan is { Diffusers: true } && wan is not { InChannels: 48, Dim: 3072 })
            {
                unusable.Add((name, "a Wan model in Diffusers' form, which the picture engine reads only for Wan 2.2 5B. Use a ComfyUI or GGUF copy of it"));
                continue;
            }
            // FastWan 2.2: Wan 2.2 5B distilled to three steps; built the same, so its name tells, or its release's own
            // form (one Diffusers file; Wan-AI's Diffusers copy of the 5B comes in pieces the engine can't load)
            if (wan is { InChannels: 48, Dim: 3072 } && (Has(name, "fastwan") || (wan.Diffusers && !name.Contains("-of-", StringComparison.OrdinalIgnoreCase))))
            {
                // The engine's docs/models/wan.md and its FastWan dgl templates: LCM, 3 steps, CFG 1 and the trained sigmas
                list.Add(WanModel(path, "FastWan 2.2 5B", FiveBAbilities, 3072, "", false, false) with
                {
                    Cfg = 1.0, Steps = 3, FixedSteps = true, SampleMethod = "lcm", Sigmas = [1.0, 0.757, 0.522, 0.0],
                    Speed = 0.5,   // one pass a step (CFG 1) where Wan 2.2 5B takes two
                    Note = "Wan 2.2 5B made quick: 3 steps.",
                });
            }
            else if (wan is { InChannels: 48, Dim: 3072 } || (wan is null && (Has(name, "ti2v") || (wan22 && Has(name, "5b")))))
            {
                // Wan 2.2 TI2V 5B: words or a picture to video in one small model (tested on an RTX 5070)
                list.Add(WanModel(path, "Wan 2.2 5B", FiveBAbilities, 3072, "", false, true));
            }
            else if ((high || low) && (wan is null ? wan22 : wan.Dim == 5120 && !wan.ClipVision))
            {
                // Wan 2.2 A14B: a high noise and a low noise half that work as one model
                var key = PairKey(name);
                var partner = files.FirstOrDefault(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase)
                                                        && PairKey(Path.GetFileName(f)) == key);
                if (partner is null)
                {
                    unusable.Add((name, $"half of a Wan 2.2 14B model: its {(high ? "low" : "high")} noise half isn't in the folder"));
                    continue;
                }
                used.Add(partner);
                var lowPath = low ? path : partner;
                var highPath = low ? partner : path;
                bool fromPicture = wan is null ? Has(name, "i2v") : wan.InChannels == 36;
                var abilities = fromPicture ? Ability.FromPicture | Ability.FirstLast : Ability.Describe;
                list.Add(WanModel(lowPath, fromPicture ? "Wan 2.2 14B (picture to video)" : "Wan 2.2 14B", abilities, 5120, highPath, false, false));
            }
            else if (wan is { FirstLast: true, Dim: 5120 } || (wan is null && Has(name, "flf2v")))
                list.Add(WanModel(path, "Wan 2.1 14B first and last", Ability.FirstLast, 5120, "", true, false));
            else if (wan is { ClipVision: true, Dim: 5120 } || (wan is null && Has(name, "i2v")))
                list.Add(WanModel(path, "Wan 2.1 14B (picture to video)", Ability.FromPicture, 5120, "", true, false));
            else if (wan is { InChannels: 36, Dim: 5120, ClipVision: false })
                unusable.Add((name, "half of a Wan 2.2 14B picture model: put high_noise or low_noise in its name so TalkBuddy can pair it"));
            else if (wan is { Dim: 1536, InChannels: 16 } || (wan is null && Has(name, "1.3b", "1_3b", "1-3b")))
                list.Add(WanModel(path, "Wan 2.1 1.3B", Ability.Describe, 1536, "", false, false));
            else if (wan is { Dim: 5120, InChannels: 16 } || (wan is null && (Has(name, "14b") || Has(name, "t2v"))))
                list.Add(WanModel(path, "Wan 2.1 14B", Ability.Describe, 5120, "", false, false));
            else
                unusable.Add((name, "a Wan model of a kind TalkBuddy doesn't know yet"));
        }
        return new Survey(list, unusable);
    }

    /// <summary>What a Wan model's insides say: width, input channels and its extra layers.</summary>
    private sealed record WanLayout(int Dim, int InChannels, bool ClipVision, bool FirstLast, bool Vace, bool SpeechToVideo)
    {
        public bool Diffusers { get; init; }

        public static WanLayout? Of(ModelHeader h)
        {
            if (PartDetective.WanPatch(h) is not { } p) return null;
            return new(p.Dim, p.InChannels,
                ClipVision: h.Has("img_emb.proj") || h.Has("condition_embedder.image_embedder"),
                FirstLast: h.Has("img_emb.emb_pos") || h.Has("image_embedder.pos_embed"),
                Vace: h.Has("vace_blocks"), SpeechToVideo: h.Has("audio_injector") || h.Has("casual_audio_encoder"))
            { Diffusers = PartDetective.IsDiffusersWan(h) };
        }
    }

    private static Model WanModel(string path, string name, Ability abilities, int dim, string highNoise, bool clipVision, bool tested)
    {
        var needs = new List<Need> { dim == 3072 ? WanVae22 : WanVae21, Umt5 };
        if (clipVision) needs.Add(ClipVisionH);
        return new Model(path, name, abilities, dim, highNoise, clipVision, tested)
        {
            Family = WanFamily, Cfg = dim == 3072 ? 6.0 : 5.0, Steps = 20, Needs = needs,
            Speed = dim == 5120 ? 3 : 1,   // the 14B models paint about three times slower
        };
    }

    /// <summary>LTX-2, HunyuanVideo 1.5 and LingBot (not tried with TalkBuddy yet), or why a file can't be used.</summary>
    private static (Model? Model, string Why) OtherFamily(string path, ModelHeader h, string name)
    {
        var video = PartDetective.VideoFamilyOf(h);
        if (video is null)
        {
            var part = PartDetective.Identify(h, name);
            return (null, part.Known ? $"{part.Name}, not a video model{WhereItBelongs(part)}" : "not a video model TalkBuddy knows");
        }
        if (video.Contains("LTX"))
        {
            var variant = PartDetective.LtxName(h, name);           // "LTX-2.3 distilled", "LTX-2.5 dev"...
            bool v25 = variant.StartsWith("LTX-2.5", StringComparison.Ordinal);
            bool distilled = variant.EndsWith("distilled", StringComparison.Ordinal);
            var needs = new List<Need> { LtxVae(v25 ? "2.5" : "2.3", distilled) };
            needs.Add(v25 ? Gemma4ForLtx : Gemma3);
            if (!v25) needs.Add(LtxConnectors(distilled));
            // LTX-2.3 distilled was tried in the Video Studio on the RTX 5070 on 2026-11-27 (Q4_K_M): Describe, Keep going
            // and First and last (which lands on the last picture, unlike Wan 2.2 5B) all worked; peak 11.4 GB.
            bool tried = !v25 && distilled;
            return (new Model(path, $"{(v25 ? "LTX-2.5" : "LTX-2.3")}{(distilled ? " distilled" : "")}",
                Ability.Describe | Ability.FromPicture | Ability.FirstLast, 4096, "", false, tried)
            {
                Family = Ltx2Family, Needs = needs, MakesSound = !v25,
                // The engine's own recipes (ltx23-distilled, ltx23-dev, ltx25-dev): 8 steps at CFG 1, else 20 at CFG 3
                Cfg = distilled ? 1.0 : 3.0, Steps = distilled ? 8 : 20, FixedSteps = distilled,
                // Measured 2026-11-27 (distilled, 832x480): 3 s in 40 s with the engine warm, 2 s in 53 s from a cold start;
                // its VAE develops 73 frames in about 3 s where Wan 2.2 5B's takes about half a minute
                Speed = distilled ? 3 : 4, Developing = 0.15,
                Note = v25 ? "Its helper files come from Lightricks on Hugging Face, which needs a free sign-in there."
                     : distilled ? "A big model (22B) that runs partly from your computer's memory, yet quick: it needs only 8 steps. Makes sound too, with its sound VAE."
                     : "A big model (22B): on a 12 GB card it runs partly from memory, so it's slow. Makes sound too, with its sound VAE.",
            }, "");
        }
        if (video.Contains("Hunyuan"))
        {
            var type = h.MetaText("model_type");
            bool Is(string s) => Has(type, s) || Has(name, s);
            if (Is("_sr") || Is("sr_distilled"))
                return (null, "a HunyuanVideo 1.5 upscaler (it sharpens clips, it doesn't film). TalkBuddy can't use this kind yet");
            bool i2v = Is("i2v");
            bool stepDistilled = Is("step_distilled");
            bool cfgDistilled = Is("cfg_distilled");
            return (new Model(path, "HunyuanVideo 1.5" + (i2v ? " (picture to video)" : "") + (stepDistilled ? ", quick" : ""),
                i2v ? Ability.FromPicture : Ability.Describe, 2048, "", false, false)
            {
                Family = HunyuanFamily, Needs = [HunyuanVae, Qwen25Vl, ByT5],
                // The engine's recipes (hunyuan-video-15-t2v / -i2v): CFG 6, 20 steps, flow shift 9 (words) or 7 (picture)
                Cfg = stepDistilled || cfgDistilled ? 1.0 : 6.0, Steps = stepDistilled ? 8 : 20, FixedSteps = stepDistilled,
                OwnFlowShift = i2v ? 7 : 9,
                Speed = stepDistilled || cfgDistilled ? 2.5 : 5,
            }, "");
        }
        if (video.Contains("LingBot"))
            return (new Model(path, "LingBot-Video", Ability.Describe | Ability.FromPicture, 2048, "", false, false)
            {
                // The engine's recipes (lingbot-video-dense / -moe): CFG 3, 20 steps
                Family = LingBotFamily, Needs = [WanVae21, Qwen3Vl4], Cfg = 3.0, Steps = 20, Speed = 1,
            }, "");
        return (null, $"{video}, which TalkBuddy can't film with yet");
    }

    private static string WhereItBelongs(PartInfo part) => part.Role switch
    {
        PartRole.Vae or PartRole.AudioVae => ". It belongs in your VAE folder",
        PartRole.TextEncoder or PartRole.ClipVision or PartRole.Connectors => ". It belongs in your text encoders folder",
        PartRole.Style => ". It belongs in your styles (LoRA) folder",
        PartRole.Painter or PartRole.AllInOne => ". It belongs in your picture models folder",
        _ => "",
    };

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
    /// The model for a kind of clip: the one used last time if it can, else a tested one that has all its
    /// files (<paramref name="ready"/>), else any ready one, else a tested one, else any.
    /// Null when no model in the folder can make that kind.
    /// </summary>
    public static Model? Pick(IReadOnlyList<Model> models, Ability need, string? lastName, Func<Model, bool>? ready = null)
    {
        var able = models.Where(m => m.Can(need)).ToList();
        ready ??= _ => true;
        return able.FirstOrDefault(m => string.Equals(m.FileName, lastName, StringComparison.OrdinalIgnoreCase))
               ?? able.FirstOrDefault(m => m.Tested && ready(m)) ?? able.FirstOrDefault(ready)
               ?? able.FirstOrDefault(m => m.Tested) ?? able.FirstOrDefault();
    }

    /// <summary>The files a model needs, found in TalkBuddy's folders, and what's still missing.</summary>
    public sealed record Setup(Model Model, string Vae, string TextEncoder, string ClipVision, string Missing)
    {
        public bool Ready => Missing.Length == 0;
        /// <summary>Download ids for the missing files, for the online helper's Get it.</summary>
        public IReadOnlyList<string> MissingIds { get; init; } = [];
        /// <summary>A language-model text encoder (LTX's Gemma, Hunyuan's Qwen2.5-VL, LingBot's Qwen3-VL).</summary>
        public string Llm { get; init; } = "";
        /// <summary>LTX-2.3's text connectors.</summary>
        public string Connectors { get; init; } = "";
        /// <summary>LTX-2's sound VAE, when it's there (optional: without it, clips are silent).</summary>
        public string Sound { get; init; } = "";
        public PictureModelFiles Files(string loraFolder, bool withSound = true) => new(Model.Path, DiffusionOnly: true, Vae: Vae,
            T5xxl: TextEncoder, Llm: Llm, LoraFolder: loraFolder, ClipVision: ClipVision, HighNoiseModel: Model.HighNoisePath,
            EmbeddingsConnectors: Connectors, AudioVae: withSound ? Sound : "");
    }

    public static Setup SetupFor(Model m, AppSettings s)
    {
        var found = new Dictionary<NeedSlot, string>();
        var missing = new List<string>();
        var ids = new List<string>();
        foreach (var need in m.Needs)
        {
            var path = FindFor(need, s);
            if (path.Length > 0) found[need.Slot] = path;
            else
            {
                missing.Add(need.Describe);
                if (need.DownloadId is { } id) ids.Add(id);
            }
        }
        string Get(NeedSlot slot) => found.TryGetValue(slot, out var p) ? p : "";
        return new Setup(m, Get(NeedSlot.Vae), Get(NeedSlot.TextEncoder), Get(NeedSlot.ClipVision), string.Join(" and ", missing))
        {
            MissingIds = ids, Llm = Get(NeedSlot.Llm), Connectors = Get(NeedSlot.Connectors),
            Sound = m.MakesSound ? FindFor(LtxSound, s) : "",
        };
    }

    /// <summary>
    /// LTX-2's sound VAE (it and its vocoder turn the sound the model makes into a waveform). Optional: without it
    /// the clips are silent. The same file serves 2.3 dev and distilled.
    /// </summary>
    public static readonly Need LtxSound = new(NeedSlot.Vae, "the LTX-2.3 sound VAE (ltx-2.3-22b-distilled_audio_vae.safetensors)", "ltx23-audio-vae",
        (p, _) => Is(p, x => x.Role == PartRole.AudioVae), n => Has(n, "ltx") && Has(n, "audio"));

    // ── The helper files video models need ──────────────────────────────────
    // Found by what they are inside (PartDetective), so a renamed file still counts; files that can't be
    // read fall back to their names. The Qwen-Image VAE is the Wan 2.1 VAE's twin, so a Wan-named one wins.

    /// <summary>The best file for a need: VAEs from the VAE folder, CLIP vision from either, the rest from the text encoders folder.</summary>
    private static string FindFor(Need need, AppSettings s)
    {
        var first = need.Slot == NeedSlot.Vae ? s.VaeModelsFolder : s.TextEncodersFolder;
        var found = PartDetective.BestIn(first, need.Fits, need.NameMatch);
        return found.Length > 0 || need.Slot != NeedSlot.ClipVision ? found : PartDetective.BestIn(s.VaeModelsFolder, need.Fits, need.NameMatch);
    }

    private static Fit Is(PartInfo p, Func<PartInfo, bool> right) => !p.Known ? Fit.Unsure : right(p) ? Fit.Right : Fit.Wrong;

    private static readonly Need WanVae22 = new(NeedSlot.Vae, "the Wan 2.2 VAE (wan2.2_vae.safetensors)", "vae-wan22",
        (p, _) => Is(p, x => x.Role == PartRole.Vae && x.Vae == VaeFamily.Wan22),
        n => Has(n, "wan2.2", "wan_2.2", "wan22") && Has(n, "vae"));
    private static readonly Need WanVae21 = new(NeedSlot.Vae, "the Wan 2.1 VAE (wan_2.1_vae.safetensors)", "vae-wan21",
        (p, n) => PartDetective.VaeFit(VaeFamily.Wan21, forQwenImage: false, forSd3: false, p, n),
        n => Has(n, "wan2.1", "wan_2.1", "wan21") && Has(n, "vae"));
    private static readonly Need Umt5 = new(NeedSlot.TextEncoder, "the UMT5-XXL text encoder (for example umt5-xxl-encoder-Q8_0.gguf)", "umt5",
        (p, _) => Is(p, x => x.Text == TextFamily.Umt5), n => Has(n, "umt5"));
    private static readonly Need ClipVisionH = new(NeedSlot.ClipVision, "the CLIP vision encoder (clip_vision_h.safetensors)", "clip-vision-h",
        (p, _) => Is(p, x => x.Role == PartRole.ClipVision), n => Has(n, "clip_vision", "clip-vision", "clipvision"));

    private static readonly Need HunyuanVae = new(NeedSlot.Vae, "the HunyuanVideo 1.5 VAE (hunyuanvideo15_vae_fp16.safetensors)", "vae-hunyuan15",
        (p, _) => Is(p, x => x.Role == PartRole.Vae && x.Vae == VaeFamily.Hunyuan15), n => Has(n, "hunyuan") && Has(n, "vae"));
    private static readonly Need ByT5 = new(NeedSlot.TextEncoder, "the byT5 glyph encoder (byt5_small_glyphxl_fp16.safetensors)", "byt5-glyph",
        (p, _) => Is(p, x => x.Text == TextFamily.ByT5), n => Has(n, "byt5"));
    private static readonly Need Qwen25Vl = new(NeedSlot.Llm, "the Qwen2.5-VL 7B text encoder (for example Qwen2.5-VL-7B-Instruct.Q8_0.gguf)", "qwen25vl-7b",
        (p, _) => Is(p, x => x.Text == TextFamily.Qwen25Vl), n => Has(n, "qwen2.5-vl", "qwen2.5_vl", "qwen_2.5_vl", "qwen25vl", "qwen25_vl"));
    private static readonly Need Qwen3Vl4 = new(NeedSlot.Llm, "the Qwen3-VL 4B text encoder (for example Qwen3VL-4B-Instruct-Q4_K_M.gguf)", "qwen3vl-4b",
        (p, _) => Is(p, x => x.Text == TextFamily.Qwen3Vl && x.Width is 0 or 2560), n => Has(n, "qwen3vl", "qwen3-vl", "qwen3_vl") && Has(n, "4b"));
    private static readonly Need Gemma3 = new(NeedSlot.Llm, "Gemma 3 12B (for example gemma-3-12b-it-Q4_K_M.gguf)", "gemma3-12b",
        (p, _) => !p.Known ? Fit.Unsure
                : p.Text == TextFamily.Gemma3 && p.Width is 0 or 3840 ? Fit.Right
                : p.Text == TextFamily.Gemma && p.Width is 0 or 3840 ? Fit.Likely : Fit.Wrong,
        n => Has(n, "gemma-3", "gemma3", "gemma_3") && Has(n, "12b"));
    private static readonly Need Gemma4ForLtx = new(NeedSlot.Llm,
        "LTX-2.5's own Gemma 4 12B (gemma4-12b-with-proj-ltx-2.5-bf16.safetensors from Lightricks/LTX-2.5, which needs a free Hugging Face sign-in)", null,
        (p, n) => !p.Known ? Fit.Unsure
                : p.Text == TextFamily.Gemma4 ? (Has(n, "ltx") || Has(n, "proj") ? Fit.Right : Fit.Likely)
                : p.Text == TextFamily.Gemma ? Fit.Likely : Fit.Wrong,
        n => Has(n, "gemma4", "gemma-4") && Has(n, "ltx"));

    /// <summary>An LTX video VAE of the right version; the one made for the same kind (dev or distilled) fits best.</summary>
    private static Need LtxVae(string version, bool distilled) => new(NeedSlot.Vae,
        version == "2.5"
            ? "the LTX-2.5 video VAE (ltx-2.5-video-vae-conv-bf16.safetensors from Lightricks/LTX-2.5, which needs a free Hugging Face sign-in)"
            : $"the LTX-2.3 {(distilled ? "distilled" : "dev")} video VAE (ltx-2.3-22b-{(distilled ? "distilled" : "dev")}_video_vae.safetensors)",
        version == "2.5" ? null : distilled ? "ltx23-vae-distilled" : "ltx23-vae-dev",
        (p, n) => !p.Known ? Fit.Unsure : p.Role == PartRole.Vae && p.Vae == VaeFamily.Ltx2 ? LtxFit(p.Name, n, version, distilled) : Fit.Wrong,
        n => Has(n, "ltx") && Has(n, version) && Has(n, "vae") && !Has(n, "audio"));

    /// <summary>LTX-2.3's text connectors, made with the model (dev and distilled each have their own).</summary>
    private static Need LtxConnectors(bool distilled) => new(NeedSlot.Connectors,
        $"the LTX-2.3 {(distilled ? "distilled" : "dev")} text connectors (ltx-2.3-22b-{(distilled ? "distilled" : "dev")}_embeddings_connectors.safetensors)",
        distilled ? "ltx23-connectors-distilled" : "ltx23-connectors-dev",
        (p, n) => !p.Known ? Fit.Unsure : p.Role == PartRole.Connectors ? LtxFit(p.Name, n, "2.3", distilled) : Fit.Wrong,
        n => Has(n, "ltx") && Has(n, "connector"));

    /// <summary>Right when version and kind match, Likely when the kind can't be told or differs, Wrong for another version.</summary>
    private static Fit LtxFit(string partName, string fileName, string version, bool distilled)
    {
        bool Mentions(string s) => partName.Contains(s, StringComparison.OrdinalIgnoreCase) || fileName.Contains(s, StringComparison.OrdinalIgnoreCase);
        var other = version == "2.5" ? "2.3" : "2.5";
        if (Mentions("LTX-" + other) && !Mentions("LTX-" + version)) return Fit.Wrong;
        bool kindKnown = Mentions("distilled") || Mentions("dev");
        bool kindMatches = distilled ? Mentions("distilled") : Mentions("dev") && !Mentions("distilled");
        return kindKnown && kindMatches ? Fit.Right : Fit.Likely;
    }

    private static string FindVae22(AppSettings s) => FindFor(WanVae22, s);
    private static string FindVae21(AppSettings s) => FindFor(WanVae21, s);
    private static string FindTextEncoder(AppSettings s) => FindFor(Umt5, s);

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
    /// Roughly how many minutes a clip takes on an RTX 5070-class card (12 GB), with the frames developed in tiles as the
    /// studio does for Wan (VideoStudioWindow.DevelopInTiles). Painting grows with steps and with pixels times latent frames
    /// (fitted to Wan 2.2 5B on 2026-11-25 and still right on engine 1206: 832x480 3 s 20 steps 36 s, 1280x704 3 s 101 s).
    /// Developing goes tile by tile (<see cref="DevelopingTiles"/>: 8 at 640x352, 10 at 832x480, 36 at 1280x704), each
    /// about 2.07 s up to 13 latent frames (3 s) and longer past that (3.45 s at 5 s), on engine 1206 with Wan 2.2's VAE;
    /// engine 1127 took 2.55 times as long a tile. Saving the clip takes about half a second per million pixel-frames.
    /// Measured 2026-12-11 on 1206: Wan 2.2 5B 832x480 3 s 66 s, 1280x704 3 s 189 s; FastWan 832x480 1 s and 3 s 33 s,
    /// 5 s 51 s, 640x352 3 s 26.5 s, 1280x704 1 s 96 s and 5 s 157 s. Families whose VAE isn't measured in tiles keep the
    /// old allowance for a crowded card. The 14B models paint about three times slower; other families carry their own
    /// guess (<see cref="Model.Speed"/>, <see cref="Model.Developing"/>).
    /// </summary>
    public static double EstimateMinutes(int width, int height, int frames, int steps, Model? model, int engineBuild = 0)
    {
        double latentFrames = (frames - 1) / (double)(model?.Family.FrameStep ?? 4) + 1;
        double tokens = width * (double)height / 1e6 * latentFrames;        // millions
        double painting = steps * 0.58 * Math.Pow(tokens / 2.0, 1.23);
        painting *= model?.Speed ?? 1;   // Wan 14B about 3x; other families are rough guesses until tried
        double perTile = 2.07 * Math.Max(1, latentFrames / 13.0) * (engineBuild is > 0 and < 1206 ? 2.55 : 1);
        double developing = DevelopingTiles(width, height) * perTile * (model?.Developing ?? 1);
        double saving = 0.5 * tokens;
        double crowded = model is null || model.IsWan ? 1 : 1 + Math.Max(0, tokens - 9) * 0.42;
        return (6 + painting + developing + saving) * crowded / 60.0;
    }

    /// <summary>
    /// How many tiles the engine develops a frame in: its 256 px tiles on Wan 2.2's latent grid (16 px a cell), overlapping
    /// by about half (sd.cpp src/runtime/tiling.cpp, sd_tiling_plan_axis, read 2026-12-11).
    /// </summary>
    internal static int DevelopingTiles(int width, int height) => TilesAlong(width / 16, 16) * TilesAlong(height / 16, 16);

    private static int TilesAlong(int cells, int tile)
    {
        if (tile >= cells) return 1;
        int extent = cells - tile;
        double target = extent / (0.5 * tile);
        int fewest = 1 + (extent - 1) / (tile - 1);
        int most = Math.Max(1, (int)(2L * extent / tile));
        int lower = Math.Clamp((int)Math.Floor(target), fewest, most);
        int upper = Math.Clamp((int)Math.Ceiling(target), fewest, most);
        double Error(int count) => Math.Abs(1.0 / count - 1.0 / target);
        return (Error(upper) < Error(lower) ? upper : lower) + 1;
    }

    /// <summary>
    /// True for clips big enough that the card runs short of memory (they still work, slowly): past about
    /// 9 million pixel-frames after the model's own time compression (4 frames per step for Wan, 8 for LTX).
    /// </summary>
    public static bool IsHeavy(int width, int height, int frames, int frameStep = 4) =>
        width * (double)height / 1e6 * ((frames - 1) / (double)frameStep + 1) > 9;

    /// <summary>"about 2 minutes", "about 30 seconds".</summary>
    public static string FormatEstimate(double minutes)
    {
        if (minutes < 0.9) return $"about {Math.Max(10, (int)Math.Round(minutes * 60 / 10) * 10)} seconds";
        double r = minutes >= 10 ? Math.Round(minutes) : Math.Round(minutes * 2) / 2;
        return r == 1 ? "about 1 minute" : $"about {r:0.#} minutes";
    }
}

/// <summary>
/// What was used to make a video take. Saved as "{clip}.recipe.json" beside the clip. <see cref="Prompt"/> is what
/// the person typed; <see cref="Description"/> is what the video model was given when prompt enhancement rewrote it
/// (null when it filmed the person's words), and <see cref="DescribedBy"/> says who wrote it. Older recipes have neither.
/// </summary>
public sealed record VideoRecipe(
    string Mode, string Prompt, string NegativePrompt, string Model, long Seed,
    int Width, int Height, int Frames, double Fps, int Steps, double Cfg,
    IReadOnlyList<VideoStyleUse> Styles, string? StartPicture, string? EndPicture, string? ContinuesClip,
    DateTime Created, string? Description = null, string? DescribedBy = null,
    string? EnhancedFrom = null, int EnhanceFactor = 0);

/// <summary>A style (LoRA) used on a take, by file name, with its strength.</summary>
public sealed record VideoStyleUse(string File, string Name, double Strength);

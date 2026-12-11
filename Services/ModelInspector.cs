using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TalkBuddy.Services;

/// <summary>Detected diffusion model family.</summary>
public enum ModelArch { AllInOne, ZImage, Anima, Flux, Sd3, QwenImage, UnknownDiffusionOnly, Unknown, Flux2, Krea2, Moss,
                        QwenImage21, Ideogram4, Ideogram46, HiDreamO1, MiniMaxH3Image, PH3Image, Flux3, MingImage, Fibo2 }

/// <summary>
/// What a model file actually is and what companion files it needs, determined by
/// reading the real tensor names from the file header (safetensors) or a bounded
/// header scan (gguf). No guessing from filenames.
/// </summary>
public sealed record ModelArchInfo(
    ModelArch Arch,
    bool   IsDiffusionOnly,  // true → load via WithDiffusionModelPath; false → WithModelPath
    bool   NeedsVae,
    bool   NeedsLlm,         // Qwen3 / Qwen2.5-VL LLM text encoder (--llm)
    bool   NeedsClipL,
    bool   NeedsClipG,
    bool   NeedsT5,
    string Label,            // short human label, e.g. "Diffusion-only model"
    string Needs)            // human requirement summary, e.g. "external VAE + Qwen3 text encoder"
{
    /// <summary>All-in-one checkpoint with SDXL's dual text encoders (conditioner.embedders), vs. SD 1.x.</summary>
    public bool IsSdxl { get; init; }

    /// <summary>
    /// Reads words only with CLIP (classic SD 1.x/2.x/SDXL checkpoints), about 75 word pieces at a time. False for
    /// all-in-one files that carry T5 or a language model inside (SD3, FLUX Kontext and the like).
    /// </summary>
    public bool ClipOnly { get; init; }

    /// <summary>
    /// The exact VAE family, read from the model's picture input (see <see cref="PartDetective.Refine"/>),
    /// or the family's usual one when the header can't be read. Unknown when there's no rule.
    /// </summary>
    public VaeFamily NeedVae { get; init; }

    /// <summary>The language-model text encoder it needs (family and width), when it needs one.</summary>
    public TextNeed? NeedLlm { get; init; }

    /// <summary>
    /// Needs its text encoder's word list as a separate tokenizer.json (the engine's <c>--tokenizer</c>):
    /// MOSS-Image, whose Qwen3.5 reads words the engine's built-in Qwen word list doesn't know.
    /// </summary>
    public bool NeedsTokenizer { get; init; }

    /// <summary>How its prompt is best written: plain descriptions, short ones, or tags with quality words (<see cref="PromptStyles"/>).</summary>
    public PromptStyle Style { get; init; } = PromptStyles.Sentences;

    /// <summary>A v-prediction checkpoint (NoobAI v-pred): the engine is told so with <c>--prediction v</c>.</summary>
    public bool VPrediction { get; init; }

    /// <summary>
    /// FLUX.3 Klein Base: the undistilled model (20 steps, CFG 4). Read from the file: the distilled Klein has a
    /// second time input for its reference pictures (<c>ref_time_in</c>), Base doesn't (BFL's, ComfyUI's and leejet's
    /// files alike, 2026-12-11).
    /// </summary>
    public bool Undistilled { get; init; }

    /// <summary>
    /// Families that came after the classic engine's last update (StableDiffusion.NET 7.0), so only the built-in
    /// picture engine can paint with them.
    /// </summary>
    public bool EngineOnly => Arch is ModelArch.Krea2 or ModelArch.Moss or ModelArch.QwenImage21 or ModelArch.Ideogram4
        or ModelArch.Ideogram46 or ModelArch.HiDreamO1 or ModelArch.MiniMaxH3Image or ModelArch.PH3Image or ModelArch.Flux3 or ModelArch.MingImage or ModelArch.Fibo2;

    /// <summary>
    /// The first picture engine build (stable-diffusion.cpp's master-N) that paints this family right, or 0 when any
    /// build TalkBuddy may find does. Before master-1218 an Ideogram 4.6 file is read as Ideogram 4: it paints, but
    /// ignores the picture to edit (seen live 2026-12-11 on master-1206).
    /// </summary>
    public int MinEngineBuild => Arch switch
    {
        ModelArch.Ideogram46 => 1218,
        _ => 0,
    };

    /// <summary>The family's name for notes ("Krea 2", "Qwen-Image 2.1"...), or "" for the older families.</summary>
    public string FamilyName => Arch switch
    {
        ModelArch.Krea2 => "Krea 2",
        ModelArch.Moss => "MOSS-Image",
        ModelArch.QwenImage21 => "Qwen-Image 2.1",
        ModelArch.Ideogram4 => "Ideogram 4",
        ModelArch.Ideogram46 => "Ideogram 4.6",
        ModelArch.HiDreamO1 => "HiDream-O1",
        ModelArch.MiniMaxH3Image => "MiniMax H3 Image",
        ModelArch.PH3Image => "P-H3 Image",
        ModelArch.Anima => "Anima",
        ModelArch.Flux3 => "FLUX.3",
        ModelArch.MingImage => "Ming-Image",
        ModelArch.Fibo2 => "Fibo 2.0",
        _ => "",
    };

    public static readonly ModelArchInfo Unknown =
        new(ModelArch.Unknown, false, false, false, false, false, false,
            "Unknown model", "couldn't read the model's header, will try standard loading");
}

/// <summary>
/// Reads model file headers to classify architecture. Authoritative source for the
/// signatures used here: the tensor names emitted by leejet/stable-diffusion.cpp and
/// the actual files in the user's library (verified 2026-06-20).
/// </summary>
public static class ModelInspector
{
    // Tensor-name signatures we look for (substring match: works for both
    // safetensors keys and gguf tensor-info names which sd.cpp keeps ASCII).
    private const string SigFirstStage   = "first_stage_model";        // baked-in VAE (SD/SDXL)
    private const string SigConditioner  = "conditioner.embedders";    // baked-in CLIP (SDXL)
    private const string SigCondStage    = "cond_stage_model";         // baked-in CLIP (SD1.x)
    private const string SigTextEncoders = "text_encoders";            // baked-in text encoders (split format)
    private const string SigAdaln        = "adaln_modulation";         // adaLN DiT (Z-Image and relatives); matched case-insensitively
    private const string SigLlmAdapter   = "llm_adapter";              // LLM conditioning adapter (cross-attn DiT family)
    private const string SigCrossAttn    = "cross_attn";               // explicit cross-attention block (NOT in single-stream Z-Image)
    private const string SigDoubleBlocks = "double_blocks";            // Flux
    private const string SigFlux2        = "double_stream_modulation"; // FLUX.2 (shared modulation, also has double/single blocks)
    private const string SigSingleBlocks = "single_blocks";            // Flux
    private const string SigJointBlocks  = "joint_blocks";             // SD3
    private const string SigQwenImage    = "transformer_blocks";       // Qwen-Image (DiT)
    private const string SigKrea2        = "txtfusion.";               // Krea 2 (its text fusion blocks read Qwen3-VL)
    private const string SigMossVideoIn  = "video_embedder.";          // MOSS-Image (picture input; the layout came from video)
    private const string SigMossShared   = "shared_block_modulation";  // MOSS-Image (one modulation shared by every layer)
    private const string SigQwenImage21  = "img_mlp.gate_up";          // Qwen-Image 2.1 (its blocks' joined gate and up layers)
    private const string SigIdeogram     = "llm_cond_proj";            // Ideogram 4 and 4.6 (reads 13 layers of Qwen3-VL 8B side by side)
    private const string SigIdeogramRef  = "ref_latent_proj";          // Ideogram 4.6 (takes reference pictures; 4.0 doesn't)
    private const string SigHiDreamTime  = "t_embedder1";              // HiDream-O1 (a language model that paints in pixels)
    private const string SigHiDreamOut   = "final_layer2";
    private const string SigH3Table      = "adaln_t_table";            // MiniMax H3 Image and P-H3 Image
    private const string SigH3Refiner    = "token_refiner";
    private const string SigFlux3In      = "emb_in.image";             // FLUX.3 Klein (its picture input; FLUX.1/.2 call it img_in)
    private const string SigFlux3Text    = "txt_mode_blocks";          // FLUX.3 (blocks that read only the words)
    private const string SigH3Audio      = "audio_patch_proj";
    private const string SigFibo2        = "perceiver.latent_queries"; // Fibo 2.0 (a perceiver gathers the words for its layers)         // P-H3 Image keeps the H3 video model's sound input; MiniMax H3 Image doesn't

    private struct Signals
    {
        public bool FirstStage, Conditioner, TextEncoders, Sdxl;
        public bool Adaln, LlmAdapter, CrossAttn, DoubleBlocks, SingleBlocks, JointBlocks, QwenImage, Flux2;
        public bool Krea2, MossVideoIn, MossShared;
        public bool QwenImage21, Ideogram, IdeogramRef, HiDreamTime, HiDreamOut, H3Table, H3Refiner, H3Audio, Flux3In, Flux3Text, Fibo2;
    }

    /// <summary>Classify a model file by reading its tensor names. Never throws.</summary>
    public static ModelArchInfo Inspect(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var sig = ext == ".gguf" ? ScanGguf(path) : ScanSafetensors(path);
            // The parts' sizes pin down the exact VAE and text encoder (and spot Chroma)
            var header = ModelHeader.Read(path);
            var info = PartDetective.Refine(Classify(sig), header);
            // How it wants its prompt: tags for Pony, Illustrious, NoobAI and Anima (read from a few of its numbers)
            return info with { Style = PromptStyles.Detect(info, path, header), VPrediction = info.Arch == ModelArch.AllInOne && PromptStyles.IsVPrediction(path, header) };
        }
        catch
        {
            return ModelArchInfo.Unknown;
        }
    }

    // ── Classification ────────────────────────────────────────────────────────

    private static ModelArchInfo Classify(Signals s)
    {
        var hasVae = s.FirstStage;
        var hasTe  = s.Conditioner || s.TextEncoders;

        // HiDream-O1: a Qwen3-VL language model that paints straight in pixels, so the one file is all it needs
        // (no VAE, no separate text encoder). Read from Solictous' GGUF 2026-12-10; the engine's hidream_o1_image.md.
        if (s.HiDreamTime && s.HiDreamOut)
            return new ModelArchInfo(ModelArch.HiDreamO1, false, false, false, false, false, false,
                "All-in-one model", "nothing: it paints in pixels, and its language model is built in");

        // All-in-one checkpoint (classic SD/SDXL): VAE + text encoder baked in.
        // This is the path that already works; keep loading it via WithModelPath.
        // Labels are intentionally generic (no brand names): we can reliably detect what a
        // model NEEDS, but not always its exact marketing name, so we lead with the requirement
        // (VAE type + encoder) which is what the user acts on.
        if (hasVae && hasTe)
            return new ModelArchInfo(ModelArch.AllInOne, false, false, false, false, false, false,
                "All-in-one checkpoint", "nothing: VAE and text encoder are built in")
            {
                IsSdxl = s.Sdxl,
                // SD/SDXL keep CLIP under cond_stage_model / conditioner; files with text_encoders or a DiT inside carry more
                ClipOnly = !s.TextEncoders && !s.DoubleBlocks && !s.JointBlocks && !s.Flux2,
            };

        // Diffusion-only file (or partial). Pick the family from the diffusion tensors
        // so we can name the exact companion files required. Order matters: test the
        // structurally-specific block layouts (Flux, SD3) BEFORE the generic adaLN
        // signal, since several DiT families use adaLN modulation internally.
        var needVae = !hasVae;

        // Krea 2 and MOSS-Image have layouts of their own (no FLUX or SD blocks), so they can go first.
        // Read from real files 2026-12-10: Krea 2's first layer takes 16 VAE channels (the Qwen-Image VAE,
        // Wan 2.1's twin) and its text fusion is 2560 wide (Qwen3-VL 4B); MOSS takes 32 (the FLUX.2 VAE)
        // and reads with Qwen3.5 9B, which needs its tokenizer.json beside it.
        if (s.Krea2)
            return new ModelArchInfo(ModelArch.Krea2, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", "the Qwen-Image VAE + Qwen3-VL 4B");
        if (s.MossVideoIn && s.MossShared)
            return new ModelArchInfo(ModelArch.Moss, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", "the FLUX.2 VAE + Qwen3.5 9B and its word list")
            { NeedsTokenizer = true };

        // Newer families, each with a layout of its own (read from real files' headers 2026-12-10; the engine's
        // docs and recipes say what goes with them). Ideogram goes before Z-Image: both have adaln_modulation.
        if (s.Ideogram)
            return new ModelArchInfo(s.IdeogramRef ? ModelArch.Ideogram46 : ModelArch.Ideogram4, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", "the FLUX.2 VAE + Qwen3-VL 8B");
        if (s.H3Table && s.H3Refiner)
            return new ModelArchInfo(s.H3Audio ? ModelArch.PH3Image : ModelArch.MiniMaxH3Image, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", s.H3Audio ? "the P-H3 Image VAE + its text encoder" : "the MiniMax H3 Image VAE + its text encoder");
        // FLUX.3 Klein (and Klein Base): single blocks like FLUX, but split into word-only and picture-only blocks, and an
        // adaLN final layer, so it goes before FLUX and Z-Image. Read from leejet's, unsloth's and ComfyUI's files
        // 2026-12-11 (the engine's model_loader.cpp asks for the same two parts); the engine's docs/models/flux3.md.
        // Fibo 2.0 (Dev and Edit Turbo, the same layout): adaLN layers plus a cross-attention perceiver, so it goes before
        // Anima. Read from Comfy-Org's and a GGUF copy 2026-12-11; the engine's docs/models/fibo2.md.
        if (s.Fibo2)
            return new ModelArchInfo(ModelArch.Fibo2, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", "the FLUX.2 VAE + Qwen3-VL 4B");
        if (s.Flux3In && s.Flux3Text)
            return new ModelArchInfo(ModelArch.Flux3, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", "the FLUX.2 VAE + Qwen3-VL 4B");
        if (s.QwenImage21)
            return new ModelArchInfo(ModelArch.QwenImage21, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model", "the Qwen-Image 2.1 VAE + Qwen3-VL 8B");

        // FLUX.2 (klein 4B/9B, dev) keeps FLUX's double/single blocks but conditions on an LLM
        // (Qwen3 for klein, Mistral Small for dev) and uses its own VAE, so test it first.
        if (s.Flux2)
            return new ModelArchInfo(ModelArch.Flux2, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "a FLUX.2 VAE + a Qwen3 text encoder (FLUX.2 dev needs Mistral Small)");

        if (s.DoubleBlocks && s.SingleBlocks)
            return new ModelArchInfo(ModelArch.Flux, true, needVae, false, NeedsClipL: true, false, NeedsT5: true,
                "Diffusion-only model",
                "a Flux VAE + CLIP-L + T5-XXL text encoders");

        if (s.JointBlocks)
            return new ModelArchInfo(ModelArch.Sd3, true, needVae, false, NeedsClipL: true, NeedsClipG: true, NeedsT5: true,
                "Diffusion-only model",
                "a VAE + CLIP-L + CLIP-G + T5-XXL text encoders");

        // Anima (circlestone-labs, built on Cosmos-Predict2; fine-tunes such as animeStudio and novaReality): a
        // cross-attention DiT whose llm_adapter turns Qwen3 0.6B Base's words into what it reads. It develops with
        // the Qwen-Image VAE (Wan 2.1's twin), NOT a Flux/SD VAE. Read from anima-turbo-v1.2's header 2026-12-10;
        // the engine's docs/models/anima.md and recipes anima.json / anima-edit.json.
        if (s.LlmAdapter || (s.Adaln && s.CrossAttn))
            return new ModelArchInfo(ModelArch.Anima, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "the Qwen-Image VAE + Qwen3 0.6B");

        // True single-stream Z-Image (layers + SwiGLU, no cross-attention): Flux-style VAE.
        if (s.Adaln)
            return new ModelArchInfo(ModelArch.ZImage, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "a Flux-style VAE (e.g. ae.safetensors) + a Qwen3 text encoder");

        if (s.QwenImage)
            return new ModelArchInfo(ModelArch.QwenImage, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "a Qwen-Image VAE + a Qwen2.5-VL text encoder");

        // Neither baked-in components nor a recognised diffusion signature.
        // If it clearly has no VAE/encoder it's still diffusion-only; otherwise
        // fall back to the standard loader so we never regress working models.
        if (!hasVae && !hasTe)
            return new ModelArchInfo(ModelArch.UnknownDiffusionOnly, true, true, false, false, false, false,
                "Diffusion-only model",
                "an external VAE + a text encoder");

        return new ModelArchInfo(ModelArch.Unknown, false, false, false, false, false, false,
            "Checkpoint", "nothing detected, will try standard loading");
    }

    // ── safetensors: exact header keys ─────────────────────────────────────────

    private static Signals ScanSafetensors(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> lenBuf = stackalloc byte[8];
        if (fs.Read(lenBuf) != 8) return default;

        var hdrLen = BinaryPrimitives.ReadUInt64LittleEndian(lenBuf);
        // Sanity: safetensors headers are JSON; cap at 128 MB to avoid loading junk.
        if (hdrLen == 0 || hdrLen > 128UL * 1024 * 1024) return default;

        var json = new byte[(int)hdrLen];
        int read = 0;
        while (read < json.Length)
        {
            int r = fs.Read(json, read, json.Length - read);
            if (r <= 0) break;
            read += r;
        }

        var sig = new Signals();
        using var doc = JsonDocument.Parse(json.AsMemory(0, read));
        foreach (var prop in doc.RootElement.EnumerateObject())
            Apply(ref sig, prop.Name);
        return sig;
    }

    // ── gguf: bounded byte scan for ASCII tensor-name signatures ────────────────

    private static Signals ScanGguf(string path)
    {
        // Tensor-info names sit near the front of a gguf, before the tensor data blob.
        // Reading the first few MB reliably covers them without loading the whole file.
        const int window = 8 * 1024 * 1024;
        using var fs = File.OpenRead(path);
        var buf = new byte[(int)Math.Min(window, fs.Length)];
        int read = 0;
        while (read < buf.Length)
        {
            int r = fs.Read(buf, read, buf.Length - read);
            if (r <= 0) break;
            read += r;
        }

        var text = Encoding.ASCII.GetString(buf, 0, read);
        var sig = new Signals();
        Apply(ref sig, text);
        return sig;
    }

    private static void Apply(ref Signals s, string key)
    {
        // Case-insensitive: real files mix casing (adaln_modulation vs adaLN_modulation).
        const StringComparison ci = StringComparison.OrdinalIgnoreCase;
        if (key.Contains(SigFirstStage,   ci)) s.FirstStage   = true;
        if (key.Contains(SigConditioner,  ci)) { s.Conditioner = true; s.Sdxl = true; }
        if (key.Contains(SigCondStage,    ci)) s.Conditioner  = true;
        if (key.Contains(SigTextEncoders, ci)) s.TextEncoders = true;
        if (key.Contains(SigAdaln,        ci)) s.Adaln        = true;
        if (key.Contains(SigLlmAdapter,   ci)) s.LlmAdapter   = true;
        if (key.Contains(SigCrossAttn,    ci)) s.CrossAttn    = true;
        if (key.Contains(SigDoubleBlocks, ci)) s.DoubleBlocks = true;
        if (key.Contains(SigFlux2,        ci)) s.Flux2        = true;
        if (key.Contains(SigSingleBlocks, ci)) s.SingleBlocks = true;
        if (key.Contains(SigJointBlocks,  ci)) s.JointBlocks  = true;
        if (key.Contains(SigQwenImage,    ci)) s.QwenImage    = true;
        if (key.Contains(SigKrea2,        ci)) s.Krea2        = true;
        if (key.Contains(SigMossVideoIn,  ci)) s.MossVideoIn  = true;
        if (key.Contains(SigMossShared,   ci)) s.MossShared   = true;
        if (key.Contains(SigQwenImage21,  ci)) s.QwenImage21  = true;
        if (key.Contains(SigIdeogram,     ci)) s.Ideogram     = true;
        if (key.Contains(SigIdeogramRef,  ci)) s.IdeogramRef  = true;
        if (key.Contains(SigHiDreamTime,  ci)) s.HiDreamTime  = true;
        if (key.Contains(SigHiDreamOut,   ci)) s.HiDreamOut   = true;
        if (key.Contains(SigH3Table,      ci)) s.H3Table      = true;
        if (key.Contains(SigH3Refiner,    ci)) s.H3Refiner    = true;
        if (key.Contains(SigH3Audio,      ci)) s.H3Audio      = true;
        if (key.Contains(SigFlux3In,      ci)) s.Flux3In      = true;
        if (key.Contains(SigFlux3Text,    ci)) s.Flux3Text    = true;
        if (key.Contains(SigFibo2,        ci)) s.Fibo2        = true;
    }
}

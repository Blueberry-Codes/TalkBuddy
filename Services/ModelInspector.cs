using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TalkBuddy.Services;

/// <summary>Detected diffusion model family.</summary>
public enum ModelArch { AllInOne, ZImage, CrossAttnDiT, Flux, Sd3, QwenImage, UnknownDiffusionOnly, Unknown, Flux2 }

/// <summary>VAE family — for validating that a selected VAE file matches the model.</summary>
public enum VaeKind { Unknown, FluxSd, Wan }

/// <summary>Text-encoder kind — for validating a selected encoder file.</summary>
public enum EncoderKind { Unknown, Clip, T5, Llm, VisionLanguage }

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
    /// <summary>VAE family this model needs, for validating the selected VAE. Unknown = don't check.</summary>
    public VaeKind RequiredVae { get; init; } = VaeKind.Unknown;

    /// <summary>All-in-one checkpoint with SDXL's dual text encoders (conditioner.embedders), vs. SD 1.x.</summary>
    public bool IsSdxl { get; init; }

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
    // Tensor-name signatures we look for (substring match — works for both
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

    private struct Signals
    {
        public bool FirstStage, Conditioner, TextEncoders, Sdxl;
        public bool Adaln, LlmAdapter, CrossAttn, DoubleBlocks, SingleBlocks, JointBlocks, QwenImage, Flux2;
    }

    /// <summary>Classify a model file by reading its tensor names. Never throws.</summary>
    public static ModelArchInfo Inspect(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var sig = ext == ".gguf" ? ScanGguf(path) : ScanSafetensors(path);
            return Classify(sig);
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

        // All-in-one checkpoint (classic SD/SDXL) — VAE + text encoder baked in.
        // This is the path that already works; keep loading it via WithModelPath.
        // Labels are intentionally generic (no brand names) — we can reliably detect what a
        // model NEEDS, but not always its exact marketing name, so we lead with the requirement
        // (VAE type + encoder) which is what the user acts on.
        if (hasVae && hasTe)
            return new ModelArchInfo(ModelArch.AllInOne, false, false, false, false, false, false,
                "All-in-one checkpoint", "nothing: VAE and text encoder are built in") { IsSdxl = s.Sdxl };

        // Diffusion-only file (or partial). Pick the family from the diffusion tensors
        // so we can name the exact companion files required. Order matters: test the
        // structurally-specific block layouts (Flux, SD3) BEFORE the generic adaLN
        // signal, since several DiT families use adaLN modulation internally.
        var needVae = !hasVae;

        // FLUX.2 (klein 4B/9B, dev) keeps FLUX's double/single blocks but conditions on an LLM
        // (Qwen3 for klein, Mistral Small for dev) and uses its own VAE, so test it first.
        if (s.Flux2)
            return new ModelArchInfo(ModelArch.Flux2, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "a FLUX.2 VAE + a Qwen3 text encoder (FLUX.2 dev needs Mistral Small)");

        if (s.DoubleBlocks && s.SingleBlocks)
            return new ModelArchInfo(ModelArch.Flux, true, needVae, false, NeedsClipL: true, false, NeedsT5: true,
                "Diffusion-only model",
                "a Flux VAE + CLIP-L + T5-XXL text encoders") { RequiredVae = VaeKind.FluxSd };

        if (s.JointBlocks)
            return new ModelArchInfo(ModelArch.Sd3, true, needVae, false, NeedsClipL: true, NeedsClipG: true, NeedsT5: true,
                "Diffusion-only model",
                "a VAE + CLIP-L + CLIP-G + T5-XXL text encoders") { RequiredVae = VaeKind.FluxSd };

        // Cross-attention DiT with an LLM adapter (e.g. animeStudio/novaReality). Verified
        // from sd.cpp load errors: this family expects a Wan/temporal-style VAE (tensors like
        // first_stage_model.*.time_conv), NOT a Flux/SD VAE — so it must be flagged differently
        // from true single-stream Z-Image, which uses a Flux-style VAE.
        if (s.LlmAdapter || (s.Adaln && s.CrossAttn))
            return new ModelArchInfo(ModelArch.CrossAttnDiT, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "a Wan / temporal-style VAE (NOT a Flux/SD VAE) + a Qwen3 text encoder") { RequiredVae = VaeKind.Wan };

        // True single-stream Z-Image (layers + SwiGLU, no cross-attention): Flux-style VAE.
        if (s.Adaln)
            return new ModelArchInfo(ModelArch.ZImage, true, needVae, NeedsLlm: true, false, false, false,
                "Diffusion-only model",
                "a Flux-style VAE (e.g. ae.safetensors) + a Qwen3 text encoder") { RequiredVae = VaeKind.FluxSd };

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

    /// <summary>
    /// Returns a lowercased blob of all tensor names in a model/companion file
    /// (safetensors header keys joined with newlines, or a bounded gguf ASCII scan),
    /// for substring signature checks. Returns "" on any error. Shared by CompanionInspector.
    /// </summary>
    internal static string ReadNameBlob(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".gguf")
            {
                using var fs = File.OpenRead(path);
                var buf = new byte[(int)Math.Min(8L * 1024 * 1024, fs.Length)];
                int read = 0;
                while (read < buf.Length) { int r = fs.Read(buf, read, buf.Length - read); if (r <= 0) break; read += r; }
                return Encoding.ASCII.GetString(buf, 0, read).ToLowerInvariant();
            }
            else
            {
                using var fs = File.OpenRead(path);
                Span<byte> lenBuf = stackalloc byte[8];
                if (fs.Read(lenBuf) != 8) return "";
                var hdrLen = BinaryPrimitives.ReadUInt64LittleEndian(lenBuf);
                if (hdrLen == 0 || hdrLen > 128UL * 1024 * 1024) return "";
                var json = new byte[(int)hdrLen];
                int read = 0;
                while (read < json.Length) { int r = fs.Read(json, read, json.Length - read); if (r <= 0) break; read += r; }
                using var doc = JsonDocument.Parse(json.AsMemory(0, read));
                var sb = new StringBuilder();
                foreach (var prop in doc.RootElement.EnumerateObject()) { sb.Append(prop.Name); sb.Append('\n'); }
                return sb.ToString().ToLowerInvariant();
            }
        }
        catch { return ""; }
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
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TalkBuddy.Services;

/// <summary>What a file is for.</summary>
public enum PartRole { Unknown, Painter, VideoPainter, AllInOne, Vae, TextEncoder, ClipVision, Style, VisionAddOn, AudioVae, Connectors, WordList }

/// <summary>
/// VAE families, told apart by how many channels the VAE's sketches have (the first decoder layer's input):
/// 4 = SD 1.5 / SDXL, 16 = FLUX.1 (also Z-Image, Chroma and SD 3's look-alike), 32 = FLUX.2,
/// 16 with time layers = Wan 2.1 (and its twin, the Qwen-Image VAE), 48 with time layers = Wan 2.2,
/// and the video VAEs whose first layer is a wrapped 3D conv: 32 = HunyuanVideo 1.5, 128 = LTX-2.
/// </summary>
public enum VaeFamily { Unknown, Sd, Flux, Flux2, Wan21, Wan22, Hunyuan15, Ltx2, Other, QwenImage21, MiniMaxH3Image, PH3Image, MingImage }

/// <summary>Text encoder families, told apart by vocabulary size, width and a few telltale layers.</summary>
public enum TextFamily { Unknown, ClipL, ClipG, T5, Umt5, ByT5, Qwen3, Qwen3Vl, Qwen25Vl, Mistral, Gemma, Gemma3, Gemma4, OtherLlm, Qwen35, Ling }

/// <summary>
/// The helper-file slots the Lightbox and Video Studio fill. Tokenizer and Uncond are never chosen by hand: TalkBuddy
/// finds them (the word list by its insides, Ideogram 4's unconditional half beside the model).
/// </summary>
public enum HelperSlot { Vae, ClipL, ClipG, T5, Llm, ClipVision, Tokenizer, Uncond }

/// <summary>How well a helper file fits a slot for a model.</summary>
public enum Fit
{
    /// <summary>The file is readable and is the wrong kind.</summary>
    Wrong,
    /// <summary>The file couldn't be read, so only its name can be judged.</summary>
    Unsure,
    /// <summary>The right family, but a twin or a size the model doesn't pin down.</summary>
    Likely,
    /// <summary>Exactly what the model needs.</summary>
    Right,
}

/// <summary>A text encoder a model needs: its family, and its width (0 when any size will do).</summary>
public sealed record TextNeed(TextFamily Family, int Width = 0);

/// <summary>What a file turned out to be, in plain words.</summary>
public sealed record PartInfo(PartRole Role, string Name, string GoesWith = "")
{
    public VaeFamily Vae { get; init; }
    public TextFamily Text { get; init; }
    /// <summary>A text encoder's width (hidden size), or a VAE's channel count.</summary>
    public int Width { get; init; }
    /// <summary>A language model that can also see pictures (vision layers included).</summary>
    public bool HasVision { get; init; }
    /// <summary>A Qwen3-VL 4B with the P-H3 text connector inside (P-H3 Image's own text encoder).</summary>
    public bool HasConnector { get; init; }
    /// <summary>True when the file was read and recognised.</summary>
    public bool Known => Role != PartRole.Unknown;

    public static readonly PartInfo Unreadable = new(PartRole.Unknown, "");
    public static readonly PartInfo Unrecognised = new(PartRole.Unknown, "a file TalkBuddy doesn't recognise");

    /// <summary>"This is the FLUX.2 VAE. It goes with FLUX.2 klein and FLUX.2 dev models."</summary>
    public string Sentence => !Known ? "" :
        GoesWith.Length == 0 ? $"This is {Name}." : $"This is {Name}. It goes with {GoesWith}.";
}

/// <summary>One line of "What it needs": a slot, what the model wants there, and how the chosen file fits.</summary>
public sealed record NeedRow(HelperSlot Slot, string Label, string Wants, NeedState State, string Detail, string? PartId);

public enum NeedState { Ready, Missing, Wrong, Unsure }

/// <summary>
/// The helper-file detective. Reads a file's parts list (<see cref="ModelHeader"/>) and works out what it is
/// (a VAE, a text encoder, a picture model...) and which family, from the parts' names and sizes rather than
/// the file name, so a renamed file is still recognised. A painter's own input layers say exactly what it
/// needs: FLUX.2 klein's picture input is 128 wide (32 channels: the FLUX.2 VAE) and its word input 7680
/// (three layers of a 2560-wide Qwen3: Qwen3 4B). Checked against real files 2026-11-27.
/// When a file can't be read the old name rules (<see cref="NameScore"/>) still apply.
/// No network: the download ids are only handed to the online helper, which owns the links.
/// </summary>
public static class PartDetective
{
    // ── What is this file? ──────────────────────────────────────────────────

    public static PartInfo Identify(string path)
    {
        var header = ModelHeader.Read(path);
        return header is null ? PartInfo.Unreadable : Identify(header, Path.GetFileName(path));
    }

    internal static PartInfo Identify(ModelHeader h, string fileName)
    {
        if (h.Tensors.Count == 0) return PartInfo.Unrecognised;

        if (h.Has("lora_down") || h.Has("lora_up") || h.Has(".lora_a.") || h.Has(".lora_b.") || h.Has("lora_unet_"))
            return new(PartRole.Style, "a style (LoRA), which adds a look to the model it was made for");

        // Video models first: HunyuanVideo shares FLUX's double_blocks and LTX has transformer_blocks
        if (VideoFamilyOf(h) is { } video)
            return new(PartRole.VideoPainter, $"{video}, for the Video Studio");

        if (IsPainter(h))
        {
            if (h.Has("first_stage_model.") && (h.Has("cond_stage_model.") || h.Has("conditioner.embedders")))
                return new(PartRole.AllInOne, "a complete picture model (its VAE and text encoder are built in)");
            if (IsHiDreamO1(h))
                return new(PartRole.AllInOne, "a complete picture model (HiDream-O1 paints in pixels with its own language model)");
            return new(PartRole.Painter, "a picture model");
        }

        // P-H3's text connector, the bridge from Qwen3-VL 4B's words to what P-H3 Image and MiniMax H3 Image read
        if (h.Has("sink_embedding") && h.Has("input_mean") && h.ShapeEndingWith("proj.weight") is { Length: 2 } conn)
            return new(PartRole.Connectors, "the P-H3 text connector", "Qwen3-VL 4B, for P-H3 Image and MiniMax H3 Image")
                { Width = (int)conn[0] };

        // LTX-2's sound VAE carries its own vocoder; its text connectors are four big projections
        if (h.Has("audio_vae.") && h.Has("vocoder."))
            return new(PartRole.AudioVae, "an LTX-2 sound VAE", "LTX-2 video models (for their sound)");
        if (h.ShapeEndingWith("video_aggregate_embed.weight") is { Length: 2 } agg)
            return new(PartRole.Connectors, $"the {LtxName(h, fileName)} text connectors", "the LTX-2.3 video model of the same kind (dev or distilled)")
                { Width = (int)(agg[1] / 49) };

        return IdentifyVae(h, fileName) ?? IdentifyClipVision(h) ?? IdentifyTextEncoder(h, fileName) ?? PartInfo.Unrecognised;
    }

    private static bool IsPainter(ModelHeader h) =>
        h.Has("model.diffusion_model.") || h.Has("double_blocks.") || h.Has("joint_blocks.") || h.Has("input_blocks.")
        || h.Has("transformer_blocks.") || h.Has("adaln_modulation") || (h.Has("x_embedder.") && !h.Has("decoder.x_embedder")) || h.Has("cap_embedder.")
        || h.Has("txtfusion.") || (h.Has("video_embedder.") && h.Has("shared_block_modulation"))   // Krea 2, MOSS-Image
        || h.Has("llm_cond_proj") || IsHiDreamO1(h) || (h.Has("adaln_t_table") && h.Has("token_refiner."));   // Ideogram, HiDream-O1, H3

    /// <summary>HiDream-O1: a Qwen3-VL language model with a timestep input and a pixel output of its own.</summary>
    internal static bool IsHiDreamO1(ModelHeader h) => h.Has("t_embedder1.") && h.Has("final_layer2.");

    /// <summary>
    /// MiniMax H3's video model (the picture models MiniMax H3 Image and P-H3 Image share its layout). The video model
    /// has a sound input and a 1025 x 8 timestep table (or none, unpruned); P-H3 Image keeps the sound input but its
    /// table is 4097 x 16, and MiniMax H3 Image has no sound input. Read from leejet's and AtomicChat's GGUFs 2026-12-10.
    /// </summary>
    internal static bool IsH3Video(ModelHeader h) =>
        h.Has("token_refiner.") && h.Has("audio_patch_proj") && h.ShapeEndingWith("adaln_t_table") is not [_, 16];

    /// <summary>"a Wan video model", "an LTX-2 video model"... when the file is a video model TalkBuddy knows; otherwise null.</summary>
    public static string? VideoFamilyOf(ModelHeader h)
    {
        if (IsWan(h)) return "a Wan video model";
        if (h.MetaText("general.architecture").Equals("ltxv", StringComparison.OrdinalIgnoreCase) || (h.Has("patchify_proj") && h.Has("adaln_single")))
            return "an LTX-2 video model";
        if (h.Has("byt5_in.") && h.Has("double_blocks.")) return "a HunyuanVideo 1.5 model";
        if (h.Has("patch_embedder.") && h.Has("text_embedder.") && h.Has("time_modulation")) return "a LingBot video model";
        if (IsH3Video(h)) return "a MiniMax H3 video model";
        return null;
    }

    internal static bool IsWan(ModelHeader h) => WanPatch(h) is not null && (h.Has("cross_attn") || IsDiffusersWan(h));

    /// <summary>
    /// A Wan model's width and input channels, from its first layer: five numbers in ComfyUI files and most GGUFs, four in
    /// GGUFs made with the engine's own converter (width times channels in one, then 1, 2, 2; the width is the layer's bias).
    /// </summary>
    internal static (int Dim, int InChannels)? WanPatch(ModelHeader h)
    {
        var p = h.ShapeEndingWith("patch_embedding.weight");
        if (p is { Length: 5 }) return ((int)p[0], (int)p[1]);
        if (p is [var flat, 1, 2, 2] && h.ShapeEndingWith("patch_embedding.bias") is [var dim] && dim > 0 && flat % dim == 0)
            return ((int)dim, (int)(flat / dim));
        return null;
    }

    /// <summary>A Wan model with Diffusers' layer names (attn1/attn2): FastWan's own release comes this way.</summary>
    internal static bool IsDiffusersWan(ModelHeader h) => h.Has(".attn2.to_k") && h.Has("condition_embedder.") && !h.Has("cross_attn");

    /// <summary>"LTX-2.3 distilled", "LTX-2.5 dev"...: the version from the file's metadata, else its name.</summary>
    internal static string LtxName(ModelHeader h, string fileName)
    {
        var version = h.MetaText("model_version");
        bool named(string s) => fileName.Contains(s, StringComparison.OrdinalIgnoreCase);
        var v = version.StartsWith("2.5", StringComparison.Ordinal) || named("2.5") || named("2_5") ? "2.5"
              : version.StartsWith("2.3", StringComparison.Ordinal) || named("2.3") || named("2_3") ? "2.3" : "";
        var kind = named("distilled") ? " distilled" : named("dev") ? " dev" : "";
        return $"LTX-{(v.Length > 0 ? v : "2")}{kind}";
    }

    private static PartInfo? IdentifyVae(ModelHeader h, string fileName)
    {
        // AutoencoderKL (SD, SDXL, FLUX.1, FLUX.2): decoder.conv_in is [512, channels, 3, 3]
        if (h.ShapeEndingWith("decoder.conv_in.weight") is { Length: 4 } kl)
            return VaePart(kl[1] switch { 4 => VaeFamily.Sd, 16 => VaeFamily.Flux, 32 => VaeFamily.Flux2, _ => VaeFamily.Other }, (int)kl[1], fileName);
        // Wan's video VAE: decoder.conv1 is a 3D conv [width, channels, 3, 3, 3]; Qwen-Image 2.1's own VAE has the
        // same layout with 64 channels and a flat kernel [1152, 64, 1, 3, 3] (read from Comfy-Org's file 2026-12-10)
        if (h.ShapeEndingWith("decoder.conv1.weight") is { Length: 5 } wan)
        {
            // Ming-Image's VAE: Wan 2.1's layout, but it makes see-through pictures, so its last layer gives 4 colour
            // channels instead of 3 (read from Comfy-Org's ming_image_vae_bf16 2026-12-11)
            if (wan[1] == 16 && h.ShapeEndingWith("decoder.head.2.weight") is [4, ..])
                return VaePart(VaeFamily.MingImage, 16, fileName);
            return VaePart(wan[1] switch { 16 => VaeFamily.Wan21, 48 => VaeFamily.Wan22, 64 => VaeFamily.QwenImage21, _ => VaeFamily.Other }, (int)wan[1], fileName);
        }
        // MiniMax H3's VAEs start the decoder with a projection: 768 pixels' worth out for the picture VAEs
        // (MiniMax H3 Image's 1024 wide, P-H3 Image's 2048), 3072 for the video model's. Not interchangeable.
        if (h.ShapeEndingWith("decoder.proj_out.weight") is [var outs, var inner] && h.Has("decoder.x_embedder"))
        {
            if (outs == 768 && inner == 1024) return VaePart(VaeFamily.MiniMaxH3Image, 0, fileName);
            if (outs == 768 && inner == 2048) return VaePart(VaeFamily.PH3Image, 0, fileName);
            return new(PartRole.Vae, "the MiniMax H3 video VAE", "MiniMax H3's video model, which TalkBuddy doesn't film with yet") { Vae = VaeFamily.Other };
        }
        // HunyuanVideo 1.5 and LTX-2: decoder.conv_in wraps a 3D conv
        if (h.ShapeEndingWith("decoder.conv_in.conv.weight") is { Length: 5 } wrapped)
        {
            var part = VaePart(wrapped[1] switch { 32 => VaeFamily.Hunyuan15, 128 => VaeFamily.Ltx2, _ => VaeFamily.Other }, (int)wrapped[1], fileName);
            return part.Vae == VaeFamily.Ltx2 ? part with { Name = $"the {LtxName(h, fileName)} video VAE" } : part;
        }
        if ((h.Has("decoder.up") || h.Has("decoder.mid") || h.Has("decoder.conv")) && !h.Has("encoder.block."))
            return VaePart(VaeFamily.Other, 0, fileName);
        return null;
    }

    private static PartInfo VaePart(VaeFamily family, int channels, string fileName)
    {
        bool qwen = fileName.Contains("qwen", StringComparison.OrdinalIgnoreCase);
        bool wan = fileName.Contains("wan", StringComparison.OrdinalIgnoreCase);
        var (name, goes) = family switch
        {
            VaeFamily.Sd    => ("an SD 1.5 / SDXL VAE", "SD 1.5 and SDXL models (most have one built in)"),
            VaeFamily.Flux  => ("the FLUX.1 VAE", "FLUX.1, Z-Image and Chroma models"),
            VaeFamily.Flux2 => ("the FLUX.2 VAE", "FLUX.2 klein, FLUX.2 dev and MOSS-Image models"),
            VaeFamily.Wan21 when qwen && !wan => ("the Qwen-Image VAE", "Qwen-Image, Qwen-Image Edit and Krea 2 models"),
            VaeFamily.Wan21 when wan          => ("the Wan 2.1 VAE", "Wan 2.1 video models, Wan 2.2's 14B models and LingBot"),
            VaeFamily.Wan21 => ("the Wan 2.1 VAE or its twin, the Qwen-Image VAE", "Wan 2.1 video models, or Qwen-Image and Krea 2 models"),
            VaeFamily.Wan22 => ("the Wan 2.2 VAE", "Wan 2.2 TI2V 5B"),
            VaeFamily.Hunyuan15 => ("the HunyuanVideo 1.5 VAE", "HunyuanVideo 1.5 models"),
            VaeFamily.Ltx2  => ("an LTX-2 video VAE", "the LTX-2 video model of the same version and kind (dev or distilled)"),
            VaeFamily.QwenImage21 => ("the Qwen-Image 2.1 VAE", "Qwen-Image 2.1 models (the first Qwen-Image's VAE doesn't fit them)"),
            VaeFamily.MiniMaxH3Image => ("the MiniMax H3 Image VAE", "MiniMax H3 Image models"),
            VaeFamily.PH3Image => ("the P-H3 Image VAE", "P-H3 Image models"),
            VaeFamily.MingImage => ("the Ming-Image VAE", "Ming-Image models (it keeps see-through backgrounds)"),
            _ => (channels > 0 ? $"a VAE TalkBuddy doesn't know yet ({channels} channels)" : "a VAE TalkBuddy doesn't know yet", ""),
        };
        return new(PartRole.Vae, name, goes) { Vae = family, Width = channels };
    }

    private static PartInfo? IdentifyClipVision(ModelHeader h)
    {
        var patch = h.ShapeEndingWith("vision_model.embeddings.patch_embedding.weight")
                    ?? (h.Has("visual.transformer") ? h.ShapeEndingWith("visual.conv1.weight") : null);
        if (patch is not { Length: 4 } || h.Has("text_model.") || h.Has("embed_tokens")) return null;
        var name = patch[0] == 1280 ? "the CLIP vision H encoder" : "a CLIP vision encoder";
        return new(PartRole.ClipVision, name, "Wan 2.1's picture-to-video and first-and-last models") { Width = (int)patch[0] };
    }

    private static PartInfo? IdentifyTextEncoder(ModelHeader h, string fileName = "")
    {
        var arch = h.MetaText("general.architecture").ToLowerInvariant();
        return arch.Length > 0 ? IdentifyGgufText(h, arch) : IdentifySafetensorsText(h, fileName);
    }

    private static PartInfo? IdentifyGgufText(ModelHeader h, string arch)
    {
        var tok = h.ShapeEndingWith("token_embd.weight");
        long vocab = tok is { Length: 2 } ? tok[0] : 0;
        int width = (int)h.MetaNumber($"{arch}.embedding_length");
        if (width == 0 && tok is { Length: 2 }) width = (int)tok[1];
        var basename = h.MetaText("general.basename").ToLowerInvariant();

        if (arch is "t5encoder" or "t5")
            return vocab >= 250_000 || basename.Contains("umt5") ? Text(TextFamily.Umt5, width) : Text(TextFamily.T5, width);
        if (arch == "qwen3") return Text(TextFamily.Qwen3, width);
        if (arch == "qwen3vl") return Text(TextFamily.Qwen3Vl, width);
        if (arch == "qwen35") return Text(TextFamily.Qwen35, width);
        if (arch == "qwen35moe") return Text(TextFamily.OtherLlm, width, "a Qwen3.5 language model (the mixture-of-experts kind)");
        if (arch == "qwen3vlmoe") return Text(TextFamily.OtherLlm, width, "a Qwen3-VL language model");
        if (arch.StartsWith("qwen2", StringComparison.Ordinal))
            return width == 3584 ? Text(TextFamily.Qwen25Vl, width) : Text(TextFamily.OtherLlm, width, "a Qwen2.5 language model");
        if (arch == "gemma3") return Text(TextFamily.Gemma3, width);
        if (arch == "gemma4") return Text(TextFamily.Gemma4, width);
        if (arch.StartsWith("gemma", StringComparison.Ordinal)) return Text(TextFamily.Gemma, width);
        if (arch.StartsWith("mistral", StringComparison.Ordinal) || (arch == "llama" && vocab == 131_072))
            return Text(TextFamily.Mistral, width);
        if (arch == "clip")
        {
            if (h.MetaText("clip.has_vision_encoder") == "true" && h.MetaText("clip.has_text_encoder") != "true")
                return new(PartRole.VisionAddOn, "a vision add-on (mmproj) for a language model");
            int w = (int)h.MetaNumber("clip.text.embedding_length");
            return w == 768 ? Text(TextFamily.ClipL, w) : w == 1280 ? Text(TextFamily.ClipG, w) : null;
        }
        return Text(TextFamily.OtherLlm, width, $"{("aeiou".Contains(char.ToLowerInvariant(arch.FirstOrDefault('x'))) ? "an" : "a")} {arch} language model");
    }

    private static PartInfo? IdentifySafetensorsText(ModelHeader h, string fileName)
    {
        // CLIP text encoders: a 49,408-word vocabulary; 768 wide = CLIP-L, 1280 = CLIP-G
        if (h.ShapeEndingWith("token_embedding.weight") is { Length: 2 } clip && clip[0] == 49_408)
            return clip[1] == 768 ? Text(TextFamily.ClipL, 768) : clip[1] == 1280 ? Text(TextFamily.ClipG, 1280)
                 : Text(TextFamily.OtherLlm, (int)clip[1], "a CLIP text encoder");

        // T5 family: T5-XXL has 32,128 words, UMT5-XXL (Wan's) about 256,000, and the byT5 glyph
        // encoder (HunyuanVideo's, for lettering) reads bytes: about 1,500 "words", 1,472 wide
        if (h.Has("encoder.block."))
        {
            var emb = h.ShapeEndingWith("shared.weight") ?? h.ShapeEndingWith("encoder.embed_tokens.weight");
            if (emb is { Length: 2 })
                return emb[0] >= 250_000 ? Text(TextFamily.Umt5, (int)emb[1])
                     : emb[0] < 4_000 ? Text(TextFamily.ByT5, (int)emb[1])
                     : Text(TextFamily.T5, (int)emb[1]);
            return h.Has("relative_attention_bias") ? Text(TextFamily.T5, 0) : null;
        }

        // Language models used as text encoders
        if (h.ShapeEndingWith("embed_tokens.weight") is { Length: 2 } llm)
        {
            long vocab = llm[0];
            int width = (int)llm[1];
            bool vision = h.Has("visual.") || h.Has("vision_tower.") || h.Has("vision_model.");
            bool qkNorm = h.Has("q_norm");
            if (vocab is >= 151_000 and <= 152_100)   // Qwen's vocabulary
            {
                if (qkNorm && vision)
                {
                    var part = Text(TextFamily.Qwen3Vl, width) with { HasVision = true };
                    return h.Has("text_connector.")
                        ? part with { HasConnector = true, Name = $"{part.Name} with the P-H3 text connector", GoesWith = "P-H3 Image and MiniMax H3 Image models" }
                        : part;
                }
                if (qkNorm) return Text(TextFamily.Qwen3, width);
                return width == 3584 ? Text(TextFamily.Qwen25Vl, width) with { HasVision = vision }
                                     : Text(TextFamily.OtherLlm, width, "a Qwen2.5 language model");
            }
            // Qwen3.5's bigger vocabulary (248,320 words with its special ones; checked on Comfy-Org's copy 2026-12-10)
            if (vocab is >= 248_000 and <= 248_400) return Text(TextFamily.Qwen35, width) with { HasVision = vision };
            if (vocab == 131_072) return Text(TextFamily.Mistral, width) with { HasVision = vision };
            // Ming-Image's text encoder: Ling-mini-2.0 (157,184 words) with Ming's own connector beside it; a plain Ling
            // without the connector can't be used (the engine asks for both). Read from Comfy-Org's and a GGUF copy 2026-12-11.
            if (vocab is >= 156_800 and <= 157_400)
                return h.Has("proj_directvlm") ? Text(TextFamily.Ling, width) : Text(TextFamily.OtherLlm, width, "a Ling language model (without Ming-Image's connector)");
            if (vocab >= 256_000)
            {
                // Gemma 3 and 4 share a vocabulary; the version is in the name (LTX-2.5 ships its own Gemma 4)
                bool named(string s) => fileName.Contains(s, StringComparison.OrdinalIgnoreCase);
                var family = named("gemma4") || named("gemma-4") || named("gemma_4") ? TextFamily.Gemma4
                           : named("gemma3") || named("gemma-3") || named("gemma_3") ? TextFamily.Gemma3 : TextFamily.Gemma;
                return Text(family, width) with { HasVision = vision };
            }
            return Text(TextFamily.OtherLlm, width, "a language model");
        }
        return null;
    }

    private static PartInfo Text(TextFamily family, int width, string? name = null)
    {
        var (n, goes) = family switch
        {
            TextFamily.ClipL => ("the CLIP-L text encoder", "FLUX.1 and SD 3 models"),
            TextFamily.ClipG => ("the CLIP-G text encoder", "SD 3 models"),
            TextFamily.T5    => ("the T5-XXL text encoder", "FLUX.1, Chroma and SD 3 models"),
            TextFamily.Umt5  => ("the UMT5-XXL text encoder", "Wan video models"),
            TextFamily.ByT5  => ("the byT5 glyph encoder", "HunyuanVideo 1.5 (it reads lettering in your description)"),
            TextFamily.Qwen3Vl => width switch
            {
                2560 => ("Qwen3-VL 4B", "FLUX.3 Klein, Fibo 2.0, Krea 2 models and LingBot video models (and, with the P-H3 text connector, P-H3 Image)"),
                4096 => ("Qwen3-VL 8B", "Qwen-Image 2.1 and Ideogram 4 models"),
                5120 => ("Qwen3-VL 32B", "MiniMax H3 Image and P-H3 Image models"),
                _ => ("a Qwen3-VL language model", ""),
            },
            TextFamily.Qwen35 => (width == 4096 ? "Qwen3.5 9B" : "a Qwen3.5 language model", width == 4096 ? "MOSS-Image models (with its word list, tokenizer.json)" : ""),
            TextFamily.Ling => ("Ming-Image's text encoder (Ling-mini-2.0)", "Ming-Image models of the same version (0.1 or 0.2), with Ling's word list"),
            TextFamily.Gemma3 => (width == 3840 ? "Gemma 3 12B" : "a Gemma 3 language model", width == 3840 ? "LTX-2.3 video models" : ""),
            TextFamily.Gemma4 => (width == 3840 ? "Gemma 4 12B" : "a Gemma 4 language model", width == 3840 ? "LTX-2.5 video models (its own version, with the projection)" : ""),
            TextFamily.Qwen3 => (Qwen3Name(width), width switch
            {
                1024 => "Anima models",
                2560 => "Z-Image and FLUX.2 klein 4B models",
                4096 => "FLUX.2 klein 9B models",
                _ => "",
            }),
            TextFamily.Qwen25Vl => ("the Qwen2.5-VL 7B text encoder", "Qwen-Image, Qwen-Image Edit and HunyuanVideo 1.5 models"),
            TextFamily.Mistral  => (width switch
            {
                3072 => "Ministral 3B",
                5120 => "Mistral Small (24B)",
                _ => "a Mistral language model",
            }, width == 5120 ? "FLUX.2 dev models" : ""),
            TextFamily.Gemma => ("a Gemma language model", ""),
            _ => (name ?? "a language model", ""),
        };
        return new(PartRole.TextEncoder, name ?? n, goes) { Text = family, Width = width };
    }

    private static string Qwen3Name(int width) => width switch
    {
        1024 => "Qwen3 0.6B",
        2048 => "Qwen3 1.7B",
        2560 => "Qwen3 4B",
        4096 => "Qwen3 8B",
        5120 => "Qwen3 14B or 32B",
        _ => "a Qwen3 language model",
    };

    // ── What does a picture model need? ─────────────────────────────────────

    /// <summary>
    /// Adds the exact needs a diffusion-only model's own input layers reveal: which VAE family (from the
    /// picture input's channels) and which text encoder width (from the word input). Without a readable
    /// header the family's usual needs are used. Also spots Chroma (FLUX.1-style, but no CLIP-L).
    /// </summary>
    internal static ModelArchInfo Refine(ModelArchInfo info, ModelHeader? h)
    {
        if (!info.IsDiffusionOnly) return info;
        // Ming-Image has Z-Image's layout and widths, without Z-Image's two pad tokens (the engine tells them apart the
        // same way). Only from the whole parts list: a partial scan must never turn a Z-Image into Ming.
        if (info.Arch == ModelArch.ZImage && h is not null && h.ShapeEndingWith("cap_embedder.1.weight") is not null
            && h.ShapeEndingWith("x_pad_token") is null && h.ShapeEndingWith("cap_pad_token") is null)
            info = info with { Arch = ModelArch.MingImage, NeedsTokenizer = true,
                               Needs = "the Ming-Image VAE + its own text encoder (Ling-mini-2.0) and Ling's word list" };
        var vae = info.Arch switch
        {
            ModelArch.Flux or ModelArch.ZImage or ModelArch.Sd3 => VaeFamily.Flux,
            ModelArch.Flux2 or ModelArch.Moss or ModelArch.Ideogram4 or ModelArch.Ideogram46 or ModelArch.Flux3 or ModelArch.Fibo2 => VaeFamily.Flux2,
            ModelArch.QwenImage or ModelArch.Anima or ModelArch.Krea2 => VaeFamily.Wan21,
            ModelArch.QwenImage21 => VaeFamily.QwenImage21,
            ModelArch.MiniMaxH3Image => VaeFamily.MiniMaxH3Image,
            ModelArch.PH3Image => VaeFamily.PH3Image,
            ModelArch.MingImage => VaeFamily.MingImage,
            _ => VaeFamily.Unknown,
        };
        TextNeed? llm = info.Arch switch
        {
            ModelArch.ZImage => new(TextFamily.Qwen3, 2560),
            ModelArch.Flux2 => new(TextFamily.Qwen3),
            ModelArch.QwenImage => new(TextFamily.Qwen25Vl, 3584),
            ModelArch.Anima => new(TextFamily.Qwen3, 1024),
            ModelArch.Krea2 or ModelArch.Flux3 or ModelArch.Fibo2 => new(TextFamily.Qwen3Vl, 2560),
            ModelArch.Moss => new(TextFamily.Qwen35, 4096),
            // Qwen-Image 2.1 and Ideogram read Qwen3-VL 8B; the H3 picture models read 5120 wide: Qwen3-VL 32B, or
            // Qwen3-VL 4B through the P-H3 text connector (see Check)
            ModelArch.QwenImage21 or ModelArch.Ideogram4 or ModelArch.Ideogram46 => new(TextFamily.Qwen3Vl, 4096),
            ModelArch.MiniMaxH3Image or ModelArch.PH3Image => new(TextFamily.Qwen3Vl, 5120),
            ModelArch.MingImage => new(TextFamily.Ling, 2048),
            _ => null,
        };
        if (h is null) return info with { NeedVae = vae, NeedLlm = llm };

        long In(string suffix) => h.ShapeEndingWith(suffix) is { Length: >= 2 } s ? s[1] : 0;
        long latent = info.Arch switch
        {
            ModelArch.Flux or ModelArch.Flux2 or ModelArch.QwenImage => In("img_in.weight") / 4,   // 2x2 patches
            ModelArch.ZImage => In("x_embedder.weight") / 4,
            ModelArch.Krea2 => In("first.weight") / 4,
            ModelArch.Flux3 => In("emb_in.image.weight") / 4,   // 2x2 patches
            ModelArch.Fibo2 => In("x_embedder.weight") / 4,
            ModelArch.Moss => In("video_embedder.weight") / 4,
            ModelArch.Ideogram4 or ModelArch.Ideogram46 => In("input_proj.weight") / 4,
            ModelArch.Anima => Math.Max(0, In("x_embedder.proj.1.weight") / 4 - 1),   // 2x2 patches of the latent plus a mask channel
            ModelArch.Sd3 => In("x_embedder.proj.weight"),
            _ => 0,
        };
        vae = info.Arch == ModelArch.MingImage ? vae : latent switch
        {
            16 => vae == VaeFamily.Wan21 ? VaeFamily.Wan21 : VaeFamily.Flux,
            32 => VaeFamily.Flux2,
            4 => VaeFamily.Sd,
            _ => vae,
        };

        switch (info.Arch)
        {
            case ModelArch.Flux2:
                // FLUX.2 reads three layers of its language model side by side
                llm = (In("txt_in.weight") / 3) switch
                {
                    2560 => new TextNeed(TextFamily.Qwen3, 2560),
                    4096 => new TextNeed(TextFamily.Qwen3, 4096),
                    5120 => new TextNeed(TextFamily.Mistral, 5120),
                    _ => llm,
                };
                info = info with
                {
                    Needs = llm switch
                    {
                        { Family: TextFamily.Qwen3, Width: 2560 } => "the FLUX.2 VAE + Qwen3 4B",
                        { Family: TextFamily.Qwen3, Width: 4096 } => "the FLUX.2 VAE + Qwen3 8B",
                        { Family: TextFamily.Mistral } => "the FLUX.2 VAE + Mistral Small (24B)",
                        _ => info.Needs,
                    },
                };
                break;
            case ModelArch.ZImage when In("cap_embedder.1.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen3, (int)w);
                break;
            case ModelArch.QwenImage when In("txt_in.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen25Vl, (int)w);
                break;
            case ModelArch.Krea2 when In("layerwise_blocks.0.attn.wq.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen3Vl, (int)w);   // its text fusion is as wide as the language model
                break;
            case ModelArch.Fibo2 when In("perceiver.layers.0.cross_attention.to_kv.weight") is > 0 and var kv && kv % 3 == 0:
                llm = new TextNeed(TextFamily.Qwen3Vl, (int)(kv / 3));   // three of Qwen3-VL's layers side by side
                break;
            case ModelArch.Flux3:
                // FLUX.3 reads eight layers of Qwen3-VL side by side; the distilled Klein also has ref_time_in
                if (In("txt_in.weight") is > 0 and var t && t % 8 == 0)
                    llm = new TextNeed(TextFamily.Qwen3Vl, (int)(t / 8));
                info = info with { Undistilled = h.ShapeEndingWith("ref_time_in.in_layer.weight") is null };
                break;
            case ModelArch.Anima when In("llm_adapter.blocks.0.cross_attn.k_proj.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen3, (int)w);   // the adapter reads the language model's words
                break;
            case ModelArch.Moss when In("text_embedder.proj.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen35, (int)w);
                break;
            case ModelArch.QwenImage21 when In("txt_in.in_layer.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen3Vl, (int)w);
                break;
            case ModelArch.Ideogram4 or ModelArch.Ideogram46 when In("llm_cond_proj.weight") is > 0 and var w && w % 13 == 0:
                llm = new TextNeed(TextFamily.Qwen3Vl, (int)(w / 13));   // 13 of its language model's layers side by side
                break;
            case ModelArch.MiniMaxH3Image or ModelArch.PH3Image when In("condition_proj.weight") is > 0 and var w:
                llm = new TextNeed(TextFamily.Qwen3Vl, (int)w);
                break;
            case ModelArch.Flux when h.ShapeEndingWith("vector_in.in_layer.weight") is null:
                // Chroma: FLUX.1's layout without the CLIP-L input
                info = info with { NeedsClipL = false, Needs = "the FLUX.1 VAE + T5-XXL" };
                break;
        }
        return info with { NeedVae = vae, NeedLlm = llm };
    }

    // ── Does this file fit this slot? ───────────────────────────────────────

    public static Fit Check(HelperSlot slot, ModelArchInfo model, string path) => Check(slot, model, path, out _);

    public static Fit Check(HelperSlot slot, ModelArchInfo model, string path, out PartInfo part)
    {
        if (slot == HelperSlot.Tokenizer) return TokenizerFiles.Check(model.NeedLlm, path, out part);
        part = Identify(path);
        if (!part.Known) return Fit.Unsure;
        var name = Path.GetFileName(path);
        switch (slot)
        {
            case HelperSlot.Vae:
                if (part.Role != PartRole.Vae) return Fit.Wrong;
                return VaeFit(model.NeedVae, UsesQwenImageVae(model), model.Arch == ModelArch.Sd3, part, name);
            case HelperSlot.ClipL: return part.Text == TextFamily.ClipL ? Fit.Right : Fit.Wrong;
            case HelperSlot.ClipG: return part.Text == TextFamily.ClipG ? Fit.Right : Fit.Wrong;
            case HelperSlot.T5:    return part.Text == TextFamily.T5 ? Fit.Right : Fit.Wrong;
            case HelperSlot.ClipVision: return part.Role == PartRole.ClipVision ? Fit.Right : Fit.Wrong;
            case HelperSlot.Llm:
                if (part.Role != PartRole.TextEncoder) return Fit.Wrong;
                if (ReadsThroughConnector(model, part)) return part.HasConnector || ConnectorFor(path) is not null ? Fit.Right : Fit.Wrong;
                return TextFit(model.NeedLlm, part);
            case HelperSlot.Uncond:
                return part.Role == PartRole.Painter && IsIdeogramUncond(name) ? Fit.Right : Fit.Wrong;
        }
        return Fit.Unsure;
    }

    /// <summary>
    /// The H3 picture models read 5120 wide. Qwen3-VL 32B gives that by itself; Qwen3-VL 4B (2560) needs the
    /// P-H3 text connector, inside the file (P-H3 Image's own text encoder) or as a separate file beside it.
    /// </summary>
    private static bool ReadsThroughConnector(ModelArchInfo model, PartInfo part) =>
        model.Arch is ModelArch.MiniMaxH3Image or ModelArch.PH3Image && part.Text == TextFamily.Qwen3Vl && part.Width == 2560;

    /// <summary>
    /// The P-H3 text connector beside a text encoder (the engine's <c>--embeddings-connectors</c>), found by its
    /// insides, or null. Only small files are looked at: the connector is about 130 MB.
    /// </summary>
    public static string? ConnectorFor(string textEncoderPath)
    {
        try
        {
            var folder = Path.GetDirectoryName(textEncoderPath);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.safetensors").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (file.Length > 2L * 1024 * 1024 * 1024) continue;
                if (Identify(file.FullName) is { Role: PartRole.Connectors, Width: 5120 } part && part.Name.Contains("P-H3", StringComparison.Ordinal))
                    return file.FullName;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Ideogram 4 (not 4.6) paints with two files: the model and its unconditional half (the engine's
    /// <c>--uncond-diffusion-model</c>). Both have the very same parts, so only the name tells them apart.
    /// </summary>
    public static bool IsIdeogramUncond(string fileName) => fileName.Contains("uncond", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The unconditional half beside an Ideogram 4 model: an Ideogram file named "uncond" in the same folder, or null.
    /// With several (two quantizations side by side), the one named like the model wins.
    /// </summary>
    public static string? IdeogramUncondFor(string modelPath)
    {
        try
        {
            var folder = Path.GetDirectoryName(modelPath);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
            var stem = UncondStem(Path.GetFileNameWithoutExtension(modelPath));
            string? first = null;
            foreach (var file in Directory.GetFiles(folder).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                if (!IsIdeogramUncond(name) || string.Equals(file, modelPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)) continue;
                if (ModelHeader.Read(file) is not { } h || !h.Has("llm_cond_proj") || h.Has("ref_latent_proj")) continue;
                if (UncondStem(Path.GetFileNameWithoutExtension(name)) == stem) return file;
                first ??= file;
            }
            return first;
        }
        catch { }
        return null;
    }

    /// <summary>A file name without "uncond" and separators, lowercase: "ideogram-4-uncond-Q4_K_M" and "ideogram-4-Q4_K_M" agree.</summary>
    private static string UncondStem(string name) =>
        new string(name.Replace("uncond", "", StringComparison.OrdinalIgnoreCase).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>
    /// Models that want the Qwen-Image VAE rather than its twin, the Wan 2.1 VAE: Qwen-Image itself, Krea 2
    /// (Comfy-Org ships Krea 2 with the very same qwen_image_vae file; the engine's docs say Wan 2.1's works too)
    /// and Anima (its own repo ships qwen_image_vae.safetensors).
    /// </summary>
    public static bool UsesQwenImageVae(ModelArchInfo model) => model.Arch is ModelArch.QwenImage or ModelArch.Krea2 or ModelArch.Anima;

    /// <summary>How a VAE fits a wanted family. Twins share a layout, so the name decides between them.</summary>
    public static Fit VaeFit(VaeFamily want, bool forQwenImage, bool forSd3, PartInfo part, string fileName)
    {
        if (part.Role != PartRole.Vae) return part.Known ? Fit.Wrong : Fit.Unsure;
        if (want == VaeFamily.Unknown) return Fit.Unsure;
        if (part.Vae != want) return Fit.Wrong;
        bool Named(string s) => fileName.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (want == VaeFamily.Flux && forSd3) return Named("sd3") ? Fit.Right : Fit.Likely;
        if (want == VaeFamily.Wan21)
        {
            bool qwenNamed = Named("qwen") && !Named("wan");
            return forQwenImage == qwenNamed ? Fit.Right : Fit.Likely;
        }
        return Fit.Right;
    }

    public static Fit TextFit(TextNeed? need, PartInfo part)
    {
        if (part.Role != PartRole.TextEncoder) return part.Known ? Fit.Wrong : Fit.Unsure;
        if (need is null) return Fit.Unsure;
        if (part.Text != need.Family) return Fit.Wrong;
        if (need.Width != 0 && part.Width != 0 && part.Width != need.Width) return Fit.Wrong;
        return need.Width == 0 ? Fit.Likely : Fit.Right;
    }

    /// <summary>
    /// A score for picking the best helper file: a file confirmed by its insides always beats a name guess,
    /// and a known wrong file scores nothing. <paramref name="modelFileName"/> feeds the name rules.
    /// </summary>
    public static int Score(HelperSlot slot, ModelArchInfo model, string modelFileName, string path)
    {
        var fit = Check(slot, model, path);
        return fit switch
        {
            Fit.Right => 100,
            Fit.Likely => 60,
            Fit.Unsure => NameScore(slot, model, modelFileName, Path.GetFileName(path)),
            _ => 0,
        };
    }

    /// <summary>The name rules, for files that can't be read (the only rules before the detective). 0..10.</summary>
    public static int NameScore(HelperSlot slot, ModelArchInfo info, string modelFileName, string item)
    {
        var model = modelFileName.ToLowerInvariant();
        bool Has(string text, params string[] parts) => parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
        bool Qwen3Size(string text, string size) => (Has(text, "qwen3") || Has(text, "qwen_3")) && Has(text, size);
        switch (slot)
        {
            case HelperSlot.Vae:
                return info.Arch switch
                {
                    ModelArch.Flux2 => Has(item, "flux2", "flux.2", "flux_2") ? 10 : 0,
                    ModelArch.Flux or ModelArch.ZImage
                        => item.Equals("ae.safetensors", StringComparison.OrdinalIgnoreCase) || item.StartsWith("ae.", StringComparison.OrdinalIgnoreCase) ? 10
                         : Has(item, "flux2", "flux.2", "wan", "qwen") ? 0 : Has(item, "flux", "z_image", "zimage") ? 8 : 0,
                    ModelArch.QwenImage => Has(item, "qwen") ? 10 : 0,
                    ModelArch.Krea2 => Has(item, "qwen") ? 10 : Has(item, "wan2.1", "wan_2.1", "wan21") ? 6 : 0,
                    ModelArch.Moss or ModelArch.Flux3 or ModelArch.Fibo2 => Has(item, "flux2", "flux.2", "flux_2") ? 10 : 0,
                    ModelArch.Anima => Has(item, "qwen") ? 10 : Has(item, "wan2.1", "wan_2.1", "wan21") ? 6 : 0,
                    ModelArch.Sd3 => Has(item, "sd3") ? 10 : 0,
                    ModelArch.QwenImage21 => Has(item, "qwen_image_2.1", "qwen-image-2.1", "qwen_image_21", "qi2.1") ? 10 : 0,
                    ModelArch.Ideogram4 or ModelArch.Ideogram46 => Has(item, "flux2", "flux.2", "flux_2", "ideogram") ? 10 : 0,
                    ModelArch.MiniMaxH3Image => Has(item, "minimax_h3_image", "minimax-h3-image") ? 10 : 0,
                    ModelArch.PH3Image => Has(item, "p-h3", "p_h3", "ph3") ? 10 : 0,
                    ModelArch.MingImage => Has(item, "ming") ? 10 : 0,
                    _ => 0,
                };
            case HelperSlot.Llm:
                return info.Arch switch
                {
                    ModelArch.Flux2 when Has(model, "9b") => Qwen3Size(item, "8b") ? 10 : 0,
                    ModelArch.Flux2 when Has(model, "klein") => Qwen3Size(item, "4b") ? 10 : 0,
                    ModelArch.Flux2 => Has(item, "mistral") ? 10 : 0,
                    ModelArch.ZImage => Qwen3Size(item, "4b") ? 10 : Has(item, "qwen3", "qwen_3") ? 5 : 0,
                    ModelArch.Anima => Qwen3Size(item, "0.6b") || Qwen3Size(item, "06b") ? 10 : Has(item, "qwen3", "qwen_3") ? 3 : 0,
                    ModelArch.QwenImage => Has(item, "qwen2.5", "qwen_2.5", "qwen25", "2.5-vl", "2.5_vl") ? 10 : 0,
                    ModelArch.Krea2 or ModelArch.Flux3 or ModelArch.Fibo2 => Has(item, "qwen3vl", "qwen3-vl", "qwen3_vl") ? (Has(item, "4b") ? 10 : 5) : 0,
                    ModelArch.Moss => Has(item, "qwen3.5", "qwen3_5", "qwen35") ? (Has(item, "9b") ? 10 : 5) : 0,
                    ModelArch.QwenImage21 or ModelArch.Ideogram4 or ModelArch.Ideogram46
                        => Has(item, "qwen3vl", "qwen3-vl", "qwen3_vl") ? (Has(item, "8b") ? 10 : 5) : 0,
                    ModelArch.MiniMaxH3Image or ModelArch.PH3Image
                        => Has(item, "minimax_h3", "p-h3", "p_h3") || (Has(item, "qwen3vl", "qwen3-vl", "qwen3_vl") && Has(item, "32b")) ? 10 : 0,
                    ModelArch.MingImage => Has(item, "ling") ? (Has(item, "ming") ? 10 : 5) : 0,
                    _ => 0,
                };
            case HelperSlot.ClipL:
                return Has(item, "clip_l", "clip-l") || item.StartsWith("clipl", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
            case HelperSlot.ClipG:
                return Has(item, "clip_g", "clip-g") || item.StartsWith("clipg", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
            case HelperSlot.T5:
                return Has(item, "umt5") ? 0 : Has(item, "t5") ? 10 : 0;
            case HelperSlot.ClipVision:
                return Has(item, "clip_vision", "clip-vision", "clipvision") ? 10 : 0;
        }
        return 0;
    }

    /// <summary>
    /// The best file in <paramref name="folder"/> for a need, judged by <paramref name="fit"/> (the file's
    /// insides) and, for files that can't be read, <paramref name="nameMatch"/>. Never a known-wrong file. "" when none.
    /// </summary>
    public static string BestIn(string folder, Func<PartInfo, string, Fit> fit, Func<string, bool> nameMatch)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return "";
            var best = "";
            int bestScore = 0;
            foreach (var path in Directory.GetFiles(folder).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(path);
                if (!name.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".sft", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".pt", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                    continue;
                var part = Identify(path);
                int score = fit(part, name) switch
                {
                    Fit.Right => 100,
                    Fit.Likely => 60,
                    Fit.Unsure => nameMatch(name) ? 10 : 0,
                    _ => 0,
                };
                if (score > bestScore) { best = path; bestScore = score; }
            }
            return best;
        }
        catch { return ""; }
    }

    // ── "What it needs", row by row ─────────────────────────────────────────

    /// <summary>
    /// The rows for a diffusion-only model: each helper file it needs, what it wants there, and how the
    /// chosen file (from <paramref name="chosen"/>, "" when none) fits. Rows for missing or wrong files
    /// carry the download id the online helper knows (<see cref="DownloadIds"/>), or null when there's none.
    /// </summary>
    public static IReadOnlyList<NeedRow> Rows(ModelArchInfo model, Func<HelperSlot, string> chosen)
    {
        var rows = new List<NeedRow>();
        if (!model.IsDiffusionOnly) return rows;
        void Add(bool needed, HelperSlot slot, string label, string wants, string? id)
        {
            if (!needed) return;
            var path = chosen(slot);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                rows.Add(new(slot, label, wants, NeedState.Missing, "not in your folder yet", id));
                return;
            }
            var file = Path.GetFileName(path);
            var fit = Check(slot, model, path, out var part);
            if (fit == Fit.Wrong && slot == HelperSlot.Llm && ReadsThroughConnector(model, part))
            {
                rows.Add(new(slot, label, wants, NeedState.Wrong,
                    $"{file} is Qwen3-VL 4B, which needs the P-H3 text connector in the same folder for this model", id));
                return;
            }
            rows.Add(fit switch
            {
                Fit.Right => new NeedRow(slot, label, wants, NeedState.Ready, file, id),
                Fit.Likely => new NeedRow(slot, label, wants, NeedState.Ready, $"{file} (should work)", id),
                Fit.Wrong => new NeedRow(slot, label, wants, NeedState.Wrong,
                    part.GoesWith.Length > 0 ? $"{file} is {part.Name}, made for {part.GoesWith}" : $"{file} is {part.Name}", id),
                _ => new NeedRow(slot, label, wants, NeedState.Unsure, $"{file} (couldn't look inside it to check)", id),
            });
        }

        Add(model.NeedsVae, HelperSlot.Vae, "VAE", VaeWants(model), VaeId(model.NeedVae, UsesQwenImageVae(model)));
        Add(model.NeedsLlm, HelperSlot.Llm, "Text encoder", TextWants(model.NeedLlm), TextId(model.NeedLlm));
        Add(model.NeedsTokenizer, HelperSlot.Tokenizer, "Word list", TokenizerFiles.Wants(model.NeedLlm), TokenizerFiles.DownloadId(model.NeedLlm));
        Add(model.Arch == ModelArch.Ideogram4, HelperSlot.Uncond, "Unconditional half", "Ideogram 4's uncond file, beside the model", null);
        Add(model.NeedsClipL, HelperSlot.ClipL, "CLIP-L", "CLIP-L", "clip-l");
        Add(model.NeedsClipG, HelperSlot.ClipG, "CLIP-G", "CLIP-G", "clip-g");
        Add(model.NeedsT5, HelperSlot.T5, "T5-XXL", "T5-XXL", "t5xxl");
        return rows;
    }

    public static string VaeWants(ModelArchInfo model) => model.NeedVae switch
    {
        VaeFamily.Flux when model.Arch == ModelArch.Sd3 => "an SD 3 VAE",
        VaeFamily.Flux => "the FLUX.1 VAE (ae)",
        VaeFamily.Flux2 => "the FLUX.2 VAE",
        VaeFamily.Wan21 when UsesQwenImageVae(model) => "the Qwen-Image VAE",
        VaeFamily.Wan21 => "the Wan 2.1 VAE",
        VaeFamily.Wan22 => "the Wan 2.2 VAE",
        VaeFamily.Sd => "an SD VAE",
        VaeFamily.QwenImage21 => "the Qwen-Image 2.1 VAE",
        VaeFamily.MiniMaxH3Image => "the MiniMax H3 Image VAE",
        VaeFamily.PH3Image => "the P-H3 Image VAE",
        VaeFamily.MingImage => "the Ming-Image VAE",
        _ => "a VAE",
    };

    public static string TextWants(TextNeed? need) => need switch
    {
        { Family: TextFamily.Qwen3, Width: > 0 } => Qwen3Name(need.Width),
        { Family: TextFamily.Qwen3 } => "a Qwen3 text encoder",
        { Family: TextFamily.Qwen25Vl } => "Qwen2.5-VL 7B",
        { Family: TextFamily.Qwen3Vl, Width: 2560 } => "Qwen3-VL 4B",
        { Family: TextFamily.Qwen3Vl, Width: 4096 } => "Qwen3-VL 8B",
        { Family: TextFamily.Qwen3Vl, Width: 5120 } => "Qwen3-VL 32B, or Qwen3-VL 4B with the P-H3 text connector",
        { Family: TextFamily.Qwen35, Width: 4096 } => "Qwen3.5 9B",
        { Family: TextFamily.Mistral, Width: 5120 } => "Mistral Small (24B)",
        { Family: TextFamily.Umt5 } => "UMT5-XXL",
        { Family: TextFamily.Ling } => "Ming-Image's text encoder (Ling-mini-2.0, the same version as the model)",
        _ => "a language-model text encoder",
    };

    // ── Download ids (the online helper keeps the links) ────────────────────

    /// <summary>Every id TalkBuddy may ask the online helper for. Its catalog must know all of them.</summary>
    public static readonly IReadOnlyList<string> DownloadIds =
    [
        "vae-flux", "vae-flux2", "vae-qwen-image", "vae-wan21", "vae-wan22",
        "clip-l", "clip-g", "t5xxl", "umt5", "qwen3-06b", "qwen3-4b", "qwen3-8b", "qwen25vl-7b", "mistral-small", "clip-vision-h",
        // video families (VideoModels): HunyuanVideo 1.5, LTX-2.3 (dev and distilled each have their own), LingBot
        "vae-hunyuan15", "byt5-glyph", "gemma3-12b", "qwen3vl-4b",
        // Krea 2 uses qwen3vl-4b and vae-qwen-image; MOSS-Image its own Qwen3.5 9B and that model's word list
        "qwen35-9b", TokenizerFiles.Qwen35Id,
        // Qwen-Image 2.1 and Ideogram 4 read with Qwen3-VL 8B (Apache-2.0). Their own files, and the Qwen-Image 2.1 and
        // H3 VAEs, are under research or community licences: TalkBuddy never fetches those, Help points to them.
        "qwen3vl-8b",
        // Ming-Image (MIT): its VAE and Ling's word list. Its text encoder is the model's own version (0.1 or 0.2), which
        // the files can't tell apart, so Help points to it instead.
        "vae-ming-image", TokenizerFiles.LingId,
        "ltx23-vae-distilled", "ltx23-vae-dev", "ltx23-connectors-distilled", "ltx23-connectors-dev", "ltx23-audio-vae",
        // Make it bigger (PictureUpscaler) and Enhance (PictureEnhancer)
        PictureUpscaler.DownloadId, PictureEnhancer.ModelId, PictureEnhancer.VaeId,
    ];

    public static string? VaeId(VaeFamily family, bool forQwenImage) => family switch
    {
        VaeFamily.Flux => "vae-flux",
        VaeFamily.Flux2 => "vae-flux2",
        VaeFamily.Wan21 => forQwenImage ? "vae-qwen-image" : "vae-wan21",
        VaeFamily.Wan22 => "vae-wan22",
        VaeFamily.MingImage => "vae-ming-image",
        _ => null,
    };

    public static string? TextId(TextNeed? need) => need switch
    {
        { Family: TextFamily.Qwen3, Width: 1024 } => "qwen3-06b",
        { Family: TextFamily.Qwen3, Width: 2560 } => "qwen3-4b",
        { Family: TextFamily.Qwen3, Width: 4096 } => "qwen3-8b",
        { Family: TextFamily.Qwen25Vl } => "qwen25vl-7b",
        { Family: TextFamily.Mistral, Width: 5120 } => "mistral-small",
        { Family: TextFamily.Umt5 } => "umt5",
        { Family: TextFamily.Qwen3Vl, Width: 2560 } => "qwen3vl-4b",
        { Family: TextFamily.Qwen3Vl, Width: 4096 } => "qwen3vl-8b",
        { Family: TextFamily.Qwen35, Width: 4096 } => "qwen35-9b",
        _ => null,
    };
}

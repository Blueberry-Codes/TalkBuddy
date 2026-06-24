using System;

namespace TalkBuddy.Services;

/// <summary>
/// Classifies VAE and text-encoder files by their real tensor names, so the UI can
/// validate that a *selected* companion file is the right TYPE for the chosen model
/// before a (possibly very long) generation — catching e.g. "you picked a Flux VAE
/// but this model needs a Wan VAE" or "this LLM isn't Qwen3" at selection time.
/// Ground-truth based (reads the file header), never throws.
/// Signatures verified against the user's real files (2026-06-21).
/// </summary>
public static class CompanionInspector
{
    /// <summary>Is the file a Flux/SD AutoencoderKL VAE, a Wan/temporal VAE, or unknown?</summary>
    public static VaeKind InspectVae(string path)
    {
        var b = ModelInspector.ReadNameBlob(path);
        if (string.IsNullOrEmpty(b)) return VaeKind.Unknown;
        if (b.Contains("time_conv")) return VaeKind.Wan;                       // temporal / Wan VAE
        if (b.Contains("decoder.up") || b.Contains("encoder.down") || b.Contains("decoder.mid"))
            return VaeKind.FluxSd;                                             // AutoencoderKL (Flux/SD), incl. diffusers up_blocks naming
        return VaeKind.Unknown;
    }

    /// <summary>Classify a text-encoder file: CLIP, T5, an LLM (Qwen/Llama), or a vision-language model.</summary>
    public static EncoderKind InspectEncoder(string path)
    {
        var b = ModelInspector.ReadNameBlob(path);
        if (string.IsNullOrEmpty(b)) return EncoderKind.Unknown;
        if (b.Contains("vision_tower")) return EncoderKind.VisionLanguage;
        if (b.Contains("relative_attention_bias") || (b.Contains("encoder.block") && b.Contains("shared")))
            return EncoderKind.T5;
        if (b.Contains("text_model") && (b.Contains("token_embedding") || b.Contains("position_embedding")))
            return EncoderKind.Clip;
        if (b.Contains("model.layers") || b.Contains("embed_tokens") || b.Contains("token_embd") || b.Contains("blk."))
            return EncoderKind.Llm;
        return EncoderKind.Unknown;
    }

    /// <summary>True if the file is a Qwen3-style LLM (has QK-norm tensors: q_norm/k_norm or gguf attn_q_norm).</summary>
    public static bool LlmIsQwen3(string path)
    {
        var b = ModelInspector.ReadNameBlob(path);
        return b.Contains("q_norm") || b.Contains("attn_q_norm");
    }
}

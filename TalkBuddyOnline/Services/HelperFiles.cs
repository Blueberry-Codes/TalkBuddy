using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TalkBuddyOnline.Services;

/// <summary>Which TalkBuddy folder a helper file is saved in. A picture reader goes beside the chat model it's for.</summary>
public enum HelperKind { Vae, TextEncoder, Upscaler, PictureReader }

/// <summary>One helper file TalkBuddy can ask for by id (its Lightbox and Video Studio "Get it" buttons).</summary>
public sealed record HelperFile(string Id, string Title, string Purpose, string Repo, string File, double SizeGb, HelperKind Kind)
{
    public string Url => $"https://huggingface.co/{Repo}/resolve/main/{File}";

    /// <summary>The name to save it under when the file's own name says too little (a bare tokenizer.json); "" keeps it.</summary>
    public string SaveAs { get; init; } = "";

    public string SizeText => SizeGb >= 1 ? $"about {SizeGb:0.#} GB" : $"about {Math.Round(SizeGb * 1000 / 10) * 10:0} MB";
}

/// <summary>
/// The helper files TalkBuddy's picture and video models need, by the ids TalkBuddy's detective uses
/// (TalkBuddy's PartDetective.DownloadIds; a feature check keeps the two lists in step). Sources are the
/// ones stable-diffusion.cpp's model docs point to, or the official Comfy-Org repackages (their current
/// repo names, so no redirect is needed). Every link was checked to answer with the file on 2026-11-27.
/// Nothing here is gated: no sign-in needed.
/// </summary>
public static class HelperFiles
{
    public static readonly IReadOnlyList<HelperFile> All =
    [
        new("vae-flux", "FLUX.1 VAE (ae)", "turns FLUX.1, Z-Image and Chroma pictures into pixels",
            "Comfy-Org/Z-Image-Turbo", "split_files/vae/ae.safetensors", 0.34, HelperKind.Vae),
        new("vae-flux2", "FLUX.2 VAE", "turns FLUX.2 klein and FLUX.2 dev pictures into pixels",
            "Comfy-Org/Flux-2-Klein-4B", "split_files/vae/flux2-vae.safetensors", 0.34, HelperKind.Vae),
        new("vae-qwen-image", "Qwen-Image VAE", "turns Qwen-Image, Qwen-Image Edit, Krea 2 and Anima pictures into pixels",
            "Comfy-Org/Qwen-Image", "split_files/vae/qwen_image_vae.safetensors", 0.25, HelperKind.Vae),
        new("vae-wan21", "Wan 2.1 VAE", "turns Wan 2.1 and Wan 2.2 14B videos into pixels",
            "Comfy-Org/Wan-2.1", "split_files/vae/wan_2.1_vae.safetensors", 0.25, HelperKind.Vae),
        new("vae-wan22", "Wan 2.2 VAE", "turns Wan 2.2 TI2V 5B videos into pixels",
            "Comfy-Org/Wan-2.2", "split_files/vae/wan2.2_vae.safetensors", 1.41, HelperKind.Vae),
        new("clip-l", "CLIP-L text encoder", "reads your description for FLUX.1 and SD 3",
            "comfyanonymous/flux_text_encoders", "clip_l.safetensors", 0.25, HelperKind.TextEncoder),
        new("clip-g", "CLIP-G text encoder", "reads your description for SD 3",
            "Comfy-Org/stable-diffusion-3.5", "text_encoders/clip_g.safetensors", 1.39, HelperKind.TextEncoder),
        new("t5xxl", "T5-XXL text encoder (Q8)", "reads your description for FLUX.1, Chroma and SD 3",
            "city96/t5-v1_1-xxl-encoder-gguf", "t5-v1_1-xxl-encoder-Q8_0.gguf", 5.06, HelperKind.TextEncoder),
        new("umt5", "UMT5-XXL text encoder (Q8)", "reads your description for Wan video models",
            "city96/umt5-xxl-encoder-gguf", "umt5-xxl-encoder-Q8_0.gguf", 6.04, HelperKind.TextEncoder),
        // Anima's reader: Qwen3 0.6B Base (Apache-2.0; the GGUF the engine's docs/models/anima.md points to; 639,447,232
        // bytes, answers with X-Linked-ETag, checked 2026-12-10). The Anima model itself is never fetched by id (its
        // licence is non-commercial); the Qwen-Image VAE is vae-qwen-image.
        new("qwen3-06b", "Qwen3 0.6B text encoder", "reads your description for Anima",
            "mradermacher/Qwen3-0.6B-Base-GGUF", "Qwen3-0.6B-Base.Q8_0.gguf", 0.64, HelperKind.TextEncoder),
        new("qwen3-4b", "Qwen3 4B text encoder", "reads your description for Z-Image and FLUX.2 klein 4B",
            "unsloth/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf", 2.50, HelperKind.TextEncoder),
        new("qwen3-8b", "Qwen3 8B text encoder", "reads your description for FLUX.2 klein 9B",
            "unsloth/Qwen3-8B-GGUF", "Qwen3-8B-Q4_K_M.gguf", 5.03, HelperKind.TextEncoder),
        new("qwen25vl-7b", "Qwen2.5-VL 7B text encoder", "reads your description for Qwen-Image and Qwen-Image Edit",
            "mradermacher/Qwen2.5-VL-7B-Instruct-GGUF", "Qwen2.5-VL-7B-Instruct.Q8_0.gguf", 8.10, HelperKind.TextEncoder),
        new("mistral-small", "Mistral Small 3.2 text encoder", "reads your description for FLUX.2 dev",
            "unsloth/Mistral-Small-3.2-24B-Instruct-2506-GGUF", "Mistral-Small-3.2-24B-Instruct-2506-Q4_K_M.gguf", 14.33, HelperKind.TextEncoder),
        new("clip-vision-h", "CLIP vision H", "lets Wan 2.1 picture-to-video and first-and-last models see your picture",
            "Comfy-Org/Wan-2.1", "split_files/clip_vision/clip_vision_h.safetensors", 1.26, HelperKind.TextEncoder),

        // Video families beyond Wan (TalkBuddy's VideoModels), checked 2026-11-27
        new("vae-hunyuan15", "HunyuanVideo 1.5 VAE", "turns HunyuanVideo 1.5 clips into pixels",
            "Comfy-Org/Hunyuan-Video-1.5", "split_files/vae/hunyuanvideo15_vae_fp16.safetensors", 2.52, HelperKind.Vae),
        new("byt5-glyph", "byT5 glyph encoder", "reads lettering in your description for HunyuanVideo 1.5",
            "Comfy-Org/Hunyuan-Video-1.5", "split_files/text_encoders/byt5_small_glyphxl_fp16.safetensors", 0.44, HelperKind.TextEncoder),
        new("gemma3-12b", "Gemma 3 12B text encoder", "reads your description for LTX-2.3",
            "unsloth/gemma-3-12b-it-GGUF", "gemma-3-12b-it-Q4_K_M.gguf", 7.30, HelperKind.TextEncoder),
        new("qwen3vl-4b", "Qwen3-VL 4B text encoder", "reads your description for Krea 2 and LingBot-Video",
            "Qwen/Qwen3-VL-4B-Instruct-GGUF", "Qwen3VL-4B-Instruct-Q4_K_M.gguf", 2.50, HelperKind.TextEncoder),
        // Qwen's own GGUF (Apache-2.0), 5,027,784,800 bytes (checked 2026-12-10). Qwen-Image 2.1's and Ideogram's own files
        // are under research and non-commercial licences, so the helper never fetches those.
        new("qwen3vl-8b", "Qwen3-VL 8B text encoder", "reads your description for Qwen-Image 2.1 and Ideogram 4",
            "Qwen/Qwen3-VL-8B-Instruct-GGUF", "Qwen3VL-8B-Instruct-Q4_K_M.gguf", 5.03, HelperKind.TextEncoder),
        new("ltx23-vae-distilled", "LTX-2.3 distilled video VAE", "turns LTX-2.3 distilled clips into pixels",
            "unsloth/LTX-2.3-GGUF", "vae/ltx-2.3-22b-distilled_video_vae.safetensors", 1.45, HelperKind.Vae),
        new("ltx23-vae-dev", "LTX-2.3 dev video VAE", "turns LTX-2.3 dev clips into pixels",
            "unsloth/LTX-2.3-GGUF", "vae/ltx-2.3-22b-dev_video_vae.safetensors", 1.45, HelperKind.Vae),
        new("ltx23-connectors-distilled", "LTX-2.3 distilled text connectors", "connect Gemma's reading to LTX-2.3 distilled",
            "unsloth/LTX-2.3-GGUF", "text_encoders/ltx-2.3-22b-distilled_embeddings_connectors.safetensors", 2.31, HelperKind.TextEncoder),
        new("ltx23-connectors-dev", "LTX-2.3 dev text connectors", "connect Gemma's reading to LTX-2.3 dev",
            "unsloth/LTX-2.3-GGUF", "text_encoders/ltx-2.3-22b-dev_embeddings_connectors.safetensors", 2.31, HelperKind.TextEncoder),
        // One sound VAE serves dev and distilled (the repo's two copies are the same file, 364,853,140 bytes, 2026-11-28)
        new("ltx23-audio-vae", "LTX-2.3 sound VAE", "turns LTX-2.3's soundtrack into sound",
            "unsloth/LTX-2.3-GGUF", "vae/ltx-2.3-22b-distilled_audio_vae.safetensors", 0.36, HelperKind.Vae),

        // MOSS-Image (Apache-2.0): Qwen3.5 9B reads the description, with its word list beside it (the engine's
        // --tokenizer; Qwen3.5's vocabulary is bigger than the Qwen one the engine knows). Sizes 5,680,522,464 and
        // 19,989,325 bytes, both answer with X-Linked-ETag (checked 2026-12-10). The word list is saved under a
        // name of its own so it can't clash with another tokenizer.json. Krea 2 uses qwen3vl-4b and vae-qwen-image
        // (Comfy-Org's Krea 2 repo ships that very VAE file); the Krea 2 model itself is never fetched by id.
        new("qwen35-9b", "Qwen3.5 9B text encoder", "reads your description for MOSS-Image",
            "unsloth/Qwen3.5-9B-GGUF", "Qwen3.5-9B-Q4_K_M.gguf", 5.68, HelperKind.TextEncoder),
        new("qwen35-tokenizer", "Qwen3.5 word list", "tells Qwen3.5 which words it knows, for MOSS-Image",
            "OpenMOSS-Team/MOSS-Image-Base", "tokenizer/tokenizer.json", 0.02, HelperKind.TextEncoder) { SaveAs = "qwen3.5-tokenizer.json" },

        // Ming-Image (MIT, not gated; checked 2026-12-11): its RGBA VAE (253,816,696 bytes) and Ling-mini-2.0's word list
        // (12,210,709 bytes, the same file for 0.1 and 0.2). Its text encoder goes with the model's version, so not here.
        new("vae-ming-image", "Ming-Image VAE", "turns Ming-Image pictures into pixels, see-through backgrounds included",
            "Comfy-Org/Ming-Image", "vae/ming_image_vae_bf16.safetensors", 0.25, HelperKind.Vae),
        new("ling-tokenizer", "Ling word list", "tells Ming-Image's text encoder which words it knows",
            "inclusionAI/Ming-Image-0.1-Design", "mllm/tokenizer.json", 0.012, HelperKind.TextEncoder) { SaveAs = "ling-tokenizer.json" },

        // "Make it bigger" (TalkBuddy's PictureUpscaler): Real-ESRGAN x4plus, BSD-3-Clause, Comfy-Org's safetensors copy
        // (66,857,836 bytes, checked 2026-11-29; the engine reads it, the 2x model's pixel-unshuffle layout it can't)
        new("esrgan-x4", "Real-ESRGAN upscaler", "makes pictures bigger with sharp detail",
            "Comfy-Org/Real-ESRGAN", "RealESRGAN_x4plus.safetensors", 0.067, HelperKind.Upscaler),

        // "Enhance" (TalkBuddy's PictureEnhancer): RelayVSR four times, Apache-2.0, not gated. The model and the VAE made
        // for it (5,164,179,952 and 127,759,784 bytes, checked 2026-12-09); both go in the upscalers folder.
        new("relayvsr-x4", "RelayVSR model (4x)", "paints real new detail into a picture as it makes it bigger",
            "Comfy-Org/RelayVSR", "diffusion_models/relayvsr_x4_int8_convrot.safetensors", 5.16, HelperKind.Upscaler),
        new("relayvsr-vae-x4", "RelayVSR flash VAE (4x)", "turns RelayVSR's work into pixels",
            "Comfy-Org/RelayVSR", "vae/relayvsr_flash_vae_x4_fp32.safetensors", 0.128, HelperKind.Upscaler),

        // Picture readers (mmproj) for chat models that can see, by the ids TalkBuddy's PictureReaders gives: the f16
        // reader from the model's own GGUF repo. Each pair was checked 2026-12-10 by reading both files' headers there:
        // the reader's projection width equals the model's word width, and every file answers with X-Linked-ETag.
        // Saved beside the chat model under a name of its own (ReaderNameFor), never in a shared folder.
        new("reader-qwen35-0.8b", "picture reader for Qwen3.5 0.8B", "lets Qwen3.5 0.8B (or a model built on it) see the pictures you show it",
            "unsloth/Qwen3.5-0.8B-GGUF", "mmproj-F16.gguf", 0.205, HelperKind.PictureReader),
        new("reader-qwen35-2b", "picture reader for Qwen3.5 2B", "lets Qwen3.5 2B (or a model built on it) see the pictures you show it",
            "unsloth/Qwen3.5-2B-GGUF", "mmproj-F16.gguf", 0.67, HelperKind.PictureReader),
        new("reader-qwen35-4b", "picture reader for Qwen3.5 4B", "lets Qwen3.5 4B (or a model built on it) see the pictures you show it",
            "unsloth/Qwen3.5-4B-GGUF", "mmproj-F16.gguf", 0.67, HelperKind.PictureReader),
        new("reader-qwen35-9b", "picture reader for Qwen3.5 9B", "lets Qwen3.5 9B (or a model built on it) see the pictures you show it",
            "unsloth/Qwen3.5-9B-GGUF", "mmproj-F16.gguf", 0.92, HelperKind.PictureReader),
        new("reader-qwen35-27b", "picture reader for Qwen3.5 27B", "lets Qwen3.5 27B (or a model built on it) see the pictures you show it",
            "unsloth/Qwen3.5-27B-GGUF", "mmproj-F16.gguf", 0.93, HelperKind.PictureReader),
        new("reader-qwen35-35b-a3b", "picture reader for Qwen3.5 35B-A3B", "lets Qwen3.5 35B-A3B (or a model built on it) see the pictures you show it",
            "unsloth/Qwen3.5-35B-A3B-GGUF", "mmproj-F16.gguf", 0.9, HelperKind.PictureReader),
        new("reader-gemma4-e2b", "picture reader for Gemma 4 E2B", "lets Gemma 4 E2B (or a model built on it) see the pictures you show it",
            "unsloth/gemma-4-E2B-it-GGUF", "mmproj-F16.gguf", 0.99, HelperKind.PictureReader),
        new("reader-gemma4-e4b", "picture reader for Gemma 4 E4B", "lets Gemma 4 E4B (or a model built on it) see the pictures you show it",
            "unsloth/gemma-4-E4B-it-GGUF", "mmproj-F16.gguf", 0.99, HelperKind.PictureReader),
        new("reader-gemma4-26b-a4b", "picture reader for Gemma 4 26B-A4B", "lets Gemma 4 26B-A4B (or a model built on it) see the pictures you show it",
            "unsloth/gemma-4-26B-A4B-it-GGUF", "mmproj-F16.gguf", 1.19, HelperKind.PictureReader),
        new("reader-gemma4-12b", "picture reader for Gemma 4 12B", "lets Gemma 4 12B (or a model built on it) see the pictures you show it",
            "unsloth/gemma-4-12b-it-GGUF", "mmproj-F16.gguf", 0.175, HelperKind.PictureReader),
        new("reader-gemma4-31b", "picture reader for Gemma 4 31B", "lets Gemma 4 31B (or a model built on it) see the pictures you show it",
            "unsloth/gemma-4-31B-it-GGUF", "mmproj-F16.gguf", 1.2, HelperKind.PictureReader),
        new("reader-gemma3-4b", "picture reader for Gemma 3 4B", "lets Gemma 3 4B (or a model built on it) see the pictures you show it",
            "ggml-org/gemma-3-4b-it-GGUF", "mmproj-model-f16.gguf", 0.85, HelperKind.PictureReader),
        new("reader-gemma3-12b", "picture reader for Gemma 3 12B", "lets Gemma 3 12B (or a model built on it) see the pictures you show it",
            "ggml-org/gemma-3-12b-it-GGUF", "mmproj-model-f16.gguf", 0.85, HelperKind.PictureReader),
        new("reader-gemma3-27b", "picture reader for Gemma 3 27B", "lets Gemma 3 27B (or a model built on it) see the pictures you show it",
            "ggml-org/gemma-3-27b-it-GGUF", "mmproj-model-f16.gguf", 0.86, HelperKind.PictureReader),
        new("reader-qwen3vl-2b", "picture reader for Qwen3-VL 2B", "lets Qwen3-VL 2B (or a model built on it) see the pictures you show it",
            "Qwen/Qwen3-VL-2B-Instruct-GGUF", "mmproj-Qwen3VL-2B-Instruct-F16.gguf", 0.82, HelperKind.PictureReader),
        new("reader-qwen3vl-4b", "picture reader for Qwen3-VL 4B", "lets Qwen3-VL 4B (or a model built on it) see the pictures you show it",
            "Qwen/Qwen3-VL-4B-Instruct-GGUF", "mmproj-Qwen3VL-4B-Instruct-F16.gguf", 0.84, HelperKind.PictureReader),
        new("reader-qwen3vl-8b", "picture reader for Qwen3-VL 8B", "lets Qwen3-VL 8B (or a model built on it) see the pictures you show it",
            "Qwen/Qwen3-VL-8B-Instruct-GGUF", "mmproj-Qwen3VL-8B-Instruct-F16.gguf", 1.16, HelperKind.PictureReader),
        new("reader-qwen3vl-32b", "picture reader for Qwen3-VL 32B", "lets Qwen3-VL 32B (or a model built on it) see the pictures you show it",
            "Qwen/Qwen3-VL-32B-Instruct-GGUF", "mmproj-Qwen3VL-32B-Instruct-F16.gguf", 1.2, HelperKind.PictureReader),
        new("reader-qwen25vl-3b", "picture reader for Qwen2.5-VL 3B", "lets Qwen2.5-VL 3B (or a model built on it) see the pictures you show it",
            "ggml-org/Qwen2.5-VL-3B-Instruct-GGUF", "mmproj-Qwen2.5-VL-3B-Instruct-f16.gguf", 1.34, HelperKind.PictureReader),
        new("reader-qwen25vl-7b", "picture reader for Qwen2.5-VL 7B", "lets Qwen2.5-VL 7B (or a model built on it) see the pictures you show it",
            "ggml-org/Qwen2.5-VL-7B-Instruct-GGUF", "mmproj-Qwen2.5-VL-7B-Instruct-f16.gguf", 1.35, HelperKind.PictureReader),
    ];

    public static HelperFile? Find(string id) =>
        All.FirstOrDefault(f => string.Equals(f.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The name a picture reader is saved under beside its chat model: "mmproj-" + the model's name without how it was
    /// packed ("Qwable-9B-Q6_K.gguf" gives "mmproj-Qwable-9B-F16.gguf"). TalkBuddy (its VisionFiles) pairs a reader named
    /// after a model with it even when a fine-tune renamed its family inside the file; a feature check keeps the two
    /// rules in step.
    /// </summary>
    public static string ReaderNameFor(string modelPath)
    {
        var stem = Regex.Replace(Path.GetFileNameWithoutExtension(modelPath),
            @"[-_.](?:I?Q\d[\w]*|F16|F32|BF16|MXFP4[\w]*|fp16|fp32)$", "", RegexOptions.IgnoreCase);
        return $"mmproj-{stem}-F16.gguf";
    }

    /// <summary>
    /// TalkBuddy's "--beside path": the chat model a picture reader is for. Only an existing .gguf file that isn't
    /// itself a reader counts; anything else gives "" (and the downloader then won't save a reader anywhere).
    /// </summary>
    public static string BesideFromArgs(IReadOnlyList<string>? args)
    {
        if (args is null) return "";
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (!args[i].Equals("--beside", StringComparison.OrdinalIgnoreCase)) continue;
            var path = args[i + 1].Trim();
            try
            {
                if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) return "";
                if (Path.GetFileName(path).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)) return "";
                return File.Exists(path) ? Path.GetFullPath(path) : "";
            }
            catch { return ""; }
        }
        return "";
    }

    /// <summary>
    /// Reads TalkBuddy's "--get id1,id2 [--for name]" arguments. Unknown ids are left out.
    /// Returns an empty list when there's no --get.
    /// </summary>
    public static (IReadOnlyList<HelperFile> Files, string ForModel) FromArgs(IReadOnlyList<string>? args)
    {
        if (args is null) return ([], "");
        var files = new List<HelperFile>();
        var forModel = "";
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--get", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                foreach (var id in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (Find(id) is { } f && !files.Contains(f)) files.Add(f);
            }
            else if (args[i].Equals("--for", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                forModel = args[++i].Trim();
        }
        return (files, forModel.Length > 80 ? forModel[..80] : forModel);
    }

    /// <summary>
    /// TalkBuddy's "--picture-engine [--for Family]". Null when that argument isn't there, so the helper opens as usual.
    /// "" when it is there with no family. The family is trimmed and kept to 80 characters. Nothing is downloaded:
    /// the Picture engine card waits for Check for newer.
    /// </summary>
    public static string? PictureEngineFromArgs(IReadOnlyList<string>? args)
    {
        if (args is null) return null;
        bool asked = false;
        var family = "";
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--picture-engine", StringComparison.OrdinalIgnoreCase)) asked = true;
            else if (args[i].Equals("--for", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                family = args[++i].Trim();
        }
        if (!asked) return null;
        return family.Length > 80 ? family[..80] : family;
    }
}

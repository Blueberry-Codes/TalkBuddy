namespace TalkBuddy.Services;

/// <summary>
/// The picture readers (mmproj files) the online helper can fetch for a chat model that has none, chosen by what the
/// model is: its family (general.architecture) and word width, read from its header, never its name. Each pair was
/// checked on 2026-12-10 by reading both files' headers on Hugging Face: the reader hands pictures over at exactly the
/// model's word width. The helper's HelperFiles has the same ids (a feature check keeps the lists in step); it saves the
/// reader beside the model and named after it, so <see cref="VisionFiles"/> pairs them even for a fine-tune that renamed
/// its family inside the file. No UI, no network: a header read only.
/// Left out: Mistral Small 3.x (its files say "llama" at width 5120, which many unrelated models share).
/// </summary>
public static class PictureReaders
{
    /// <summary>
    /// One reader: the model family and width it fits, the helper's id, which model it was made for, its size, and
    /// words the model's name must contain when the family and width alone could mean an older model (Qwen2-VL 7B
    /// shares Qwen2.5-VL 7B's family and width, but not its picture reader).
    /// </summary>
    public sealed record Reader(string Arch, int Width, string Id, string MadeFor, double SizeGb, string[]? NameMustSay = null)
    {
        public string SizeText => SizeGb >= 1 ? $"about {SizeGb:0.#} GB" : $"about {Math.Round(SizeGb * 1000 / 10) * 10:0} MB";
    }

    private static readonly string[] Qwen25 = ["2.5", "2_5"];

    public static readonly IReadOnlyList<Reader> All =
    [
        new("qwen35",    1024, "reader-qwen35-0.8b",     "Qwen3.5 0.8B",    0.20),
        new("qwen35",    2048, "reader-qwen35-2b",       "Qwen3.5 2B",      0.67),
        new("qwen35",    2560, "reader-qwen35-4b",       "Qwen3.5 4B",      0.67),
        new("qwen35",    4096, "reader-qwen35-9b",       "Qwen3.5 9B",      0.92),
        new("qwen35",    5120, "reader-qwen35-27b",      "Qwen3.5 27B",     0.93),
        new("qwen35moe", 2048, "reader-qwen35-35b-a3b",  "Qwen3.5 35B-A3B", 0.90),
        new("gemma4",    1536, "reader-gemma4-e2b",      "Gemma 4 E2B",     0.99),
        new("gemma4",    2560, "reader-gemma4-e4b",      "Gemma 4 E4B",     0.99),
        new("gemma4",    2816, "reader-gemma4-26b-a4b",  "Gemma 4 26B-A4B", 1.19),
        new("gemma4",    3840, "reader-gemma4-12b",      "Gemma 4 12B",     0.18),
        new("gemma4",    5376, "reader-gemma4-31b",      "Gemma 4 31B",     1.20),
        new("gemma3",    2560, "reader-gemma3-4b",       "Gemma 3 4B",      0.85),
        new("gemma3",    3840, "reader-gemma3-12b",      "Gemma 3 12B",     0.85),
        new("gemma3",    5376, "reader-gemma3-27b",      "Gemma 3 27B",     0.86),
        new("qwen3vl",   2048, "reader-qwen3vl-2b",      "Qwen3-VL 2B",     0.82),
        new("qwen3vl",   2560, "reader-qwen3vl-4b",      "Qwen3-VL 4B",     0.84),
        new("qwen3vl",   4096, "reader-qwen3vl-8b",      "Qwen3-VL 8B",     1.16),
        new("qwen3vl",   5120, "reader-qwen3vl-32b",     "Qwen3-VL 32B",    1.20),
        new("qwen2vl",   2048, "reader-qwen25vl-3b",     "Qwen2.5-VL 3B",   1.34, Qwen25),
        new("qwen2vl",   3584, "reader-qwen25vl-7b",     "Qwen2.5-VL 7B",   1.35, Qwen25),
    ];

    /// <summary>The reader made for this chat model's kind, or null when the model is unknown, unreadable or not a GGUF.</summary>
    public static Reader? For(string? modelPath)
    {
        if (string.IsNullOrEmpty(modelPath) || !modelPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            if (!File.Exists(modelPath)) return null;
            var model = GgufReader.Read(modelPath);
            if (model is null || model.IsVisionProjector || model.EmbeddingLength <= 0) return null;
            var names = $"{model.Name} {model.BaseName} {Path.GetFileName(modelPath)}";
            return All.FirstOrDefault(r => string.Equals(r.Arch, model.Architecture, StringComparison.OrdinalIgnoreCase)
                && r.Width == model.EmbeddingLength
                && (r.NameMustSay is null || r.NameMustSay.Any(word => names.Contains(word, StringComparison.OrdinalIgnoreCase))));
        }
        catch { return null; }
    }

    /// <summary>
    /// The reader the online helper could fetch for a model that can't see yet: null when it already has a reader
    /// (one the engine refused is not fetched again; the same file would come back) or none is known for its kind.
    /// </summary>
    public static Reader? Missing(string? modelPath) =>
        VisionFiles.FindFor(modelPath) is null ? For(modelPath) : null;
}

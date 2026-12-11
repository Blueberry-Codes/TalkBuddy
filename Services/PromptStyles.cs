using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>How a picture model wants its prompt written.</summary>
public enum PromptForm
{
    /// <summary>Plain descriptions of any length (FLUX, SD3, Z-Image, Qwen-Image, Krea 2, MOSS...): no badge.</summary>
    Sentences,
    /// <summary>Plain words, but CLIP reads only about 75 word pieces at a time (SD 1.5 and SDXL checkpoints).</summary>
    Short,
    /// <summary>Danbooru-style tags after the family's quality words (Pony, Illustrious, NoobAI, Anima...).</summary>
    Tags,
}

/// <summary>
/// One way of prompting a model family: its form, the quality words it was trained with (they go first) and the usual
/// words to avoid. The words come from each family's own model card.
/// </summary>
public sealed record PromptStyle(string Key, string Name, PromptForm Form, string Quality, string Negative, string Note)
{
    public bool UsesTags => Form == PromptForm.Tags;

    /// <summary>The quality words one by one ("score_9", "score_8_up"...).</summary>
    public IReadOnlyList<string> QualityWords => PromptStyles.SplitTags(Quality);

    /// <summary>True when <paramref name="prompt"/> already starts with these quality words (in any order).</summary>
    public bool HasQualityWords(string? prompt)
    {
        if (Quality.Length == 0) return true;
        var first = PromptStyles.SplitTags(prompt ?? "").Take(QualityWords.Count + 2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return QualityWords.All(first.Contains);
    }

    /// <summary>The prompt with the quality words in front (unchanged when they're there already).</summary>
    public string WithQualityWords(string? prompt)
    {
        var text = (prompt ?? "").Trim().TrimStart(',', ' ');
        if (Quality.Length == 0 || HasQualityWords(text)) return text;
        return text.Length == 0 ? Quality : $"{Quality}, {text}";
    }
}

/// <summary>
/// Which prompt style a picture model wants, told from its insides where possible.
/// <list type="bullet">
/// <item>Anima is its own architecture (<see cref="ModelArch.Anima"/>).</item>
/// <item>Pony, Illustrious and NoobAI are SDXL checkpoints built just like any other, so their training shows only in the
/// numbers. Measured on 77 SDXL models (2026-12-10): Pony retrained the second text encoder (CLIP-G), and the average weight
/// of its last layer norm drops from 1.283 (SDXL) to 1.13-1.22 in every Pony model and merge; Illustrious and NoobAI
/// models keep a calmer first picture layer (spread of input_blocks.0.0's bias 0.084-0.099, SDXL and its photo
/// fine-tunes 0.104-0.114). Playground 2.5 has a calm first layer too, but its last norm (0.46) is far below
/// Illustrious's (0.61 or more), so that is checked as well.</item>
/// <item>A name can add what the numbers can't see (Animagine is trained from SDXL itself), never overrule them.</item>
/// <item>The person can choose another style per model (<see cref="AppSettings.PromptStyleChoices"/>).</item>
/// </list>
/// </summary>
public static class PromptStyles
{
    public static readonly PromptStyle Sentences = new("sentences", "Descriptions", PromptForm.Sentences, "", "",
        "reads plain descriptions, the more detail the better");

    public static readonly PromptStyle Short = new("short", "Short prompts", PromptForm.Short, "", "",
        "reads about 75 word pieces (about 50 words) at a time; words after that count for less, so put what matters first");

    // Pony Diffusion V6 XL's card: score_9, score_8_up, score_7_up first; clip skip 2 is SDXL's own setting in the engine
    public static readonly PromptStyle Pony = new("pony", "Pony", PromptForm.Tags,
        "score_9, score_8_up, score_7_up",
        "score_6, score_5, score_4",
        "was trained on short tags rather than sentences, and on its score words");

    // NoobAI's card (it carries Illustrious's quality words and adds year and rating words); the furry words of its
    // negative are left out, because they also push away an animal the person asked for
    public static readonly PromptStyle Illustrious = new("illustrious", "Illustrious or NoobAI", PromptForm.Tags,
        "masterpiece, best quality, newest, absurdres, highres, safe",
        "nsfw, worst quality, old, early, low quality, lowres, signature, username, logo, bad hands, mutated hands",
        "was trained on Danbooru tags rather than sentences, and on quality words");

    // The quality words most anime checkpoints from SD 1.5 days onward know (Animagine, Kohaku, Anything, Counterfeit...)
    public static readonly PromptStyle AnimeTags = new("anime", "Anime tags", PromptForm.Tags,
        "masterpiece, best quality, absurdres",
        "worst quality, low quality, lowres, bad anatomy, bad hands, signature, watermark, jpeg artifacts",
        "was trained on Danbooru tags rather than sentences");

    // Anima's card: tags lowercase with spaces (score tags keep their underscores), this prefix and negative
    public static readonly PromptStyle Anima = new("anima", "Anima", PromptForm.Tags,
        "masterpiece, best quality, score_7, safe",
        "worst quality, low quality, score_1, score_2, score_3, artist name, blurry, jpeg artifacts, chromatic aberration",
        "was trained on Danbooru tags (it understands plain sentences too)");

    // Anima Aesthetic was trained without quality words; its card asks not to use score words at all
    public static readonly PromptStyle AnimaAesthetic = new("anima-aesthetic", "Anima Aesthetic", PromptForm.Tags,
        "masterpiece, best quality, safe",
        "worst quality, low quality, artist name, blurry, jpeg artifacts, chromatic aberration",
        "was trained on Danbooru tags (it understands plain sentences too)");

    /// <summary>The styles a person can choose for a model, in menu order.</summary>
    public static readonly IReadOnlyList<PromptStyle> Choices = [Pony, Illustrious, AnimeTags, Anima, Short, Sentences];

    public static PromptStyle? ByKey(string? key) =>
        key is null ? null : Choices.Append(AnimaAesthetic).FirstOrDefault(s => s.Key == key);

    /// <summary>A few everyday tags, for the badge's explanation.</summary>
    public const string ExampleTags = "solo, red scarf, smile, snowing, outdoors";

    // ── Detection ──────────────────────────────────────────────────────────

    /// <summary>
    /// The style the file itself points to (see the class notes). <paramref name="info"/> is what ModelInspector found;
    /// <paramref name="header"/> may be null when the file can't be read.
    /// </summary>
    public static PromptStyle Detect(ModelArchInfo info, string path, ModelHeader? header)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        if (info.Arch == ModelArch.Anima)
            return name.Contains("aesthetic", StringComparison.OrdinalIgnoreCase) ? AnimaAesthetic : Anima;
        if (info.Arch != ModelArch.AllInOne || !info.ClipOnly) return Sentences;
        var byInsides = info.IsSdxl && header is not null ? Fingerprint(header) : null;
        return byInsides ?? ByName(name) ?? Short;
    }

    /// <summary>The fingerprint's readings for one file (NaN when a part couldn't be read); for checks and notes.</summary>
    internal readonly record struct Readings(double ClipGNorm, double OutNorm, double InSpread);

    internal const double PonyBelow = 1.232, IllustriousSpreadBelow = 0.100, IllustriousOutNormFrom = 0.58;

    /// <summary>Pony, Illustrious (NoobAI included) or null for SDXL itself and anything unreadable.</summary>
    internal static PromptStyle? Fingerprint(ModelHeader header)
    {
        var r = Read(header);
        if (r.ClipGNorm is > 0.8 and < PonyBelow) return Pony;
        if (r.InSpread < IllustriousSpreadBelow && r.OutNorm >= IllustriousOutNormFrom) return Illustrious;
        return null;
    }

    private static readonly ConcurrentDictionary<string, (long, DateTime, Readings)> _readings = new(StringComparer.OrdinalIgnoreCase);

    internal static Readings Read(ModelHeader header)
    {
        (long, DateTime) stamp = default;
        try
        {
            if (header.FilePath.Length > 0)
            {
                var file = new FileInfo(header.FilePath);
                stamp = (file.Length, file.LastWriteTimeUtc);
                if (_readings.TryGetValue(file.FullName, out var hit) && (hit.Item1, hit.Item2) == stamp) return hit.Item3;
            }
        }
        catch { }

        // The same parts under the names single-file checkpoints and the engine's own conversions use
        var clipG = header.NameEndingWith("conditioner.embedders.1.model.ln_final.weight",
                                          "cond_stage_model.1.transformer.text_model.final_layer_norm.weight",
                                          "text_encoders.clip_g.transformer.text_model.final_layer_norm.weight");
        var outNorm = header.NameEndingWith("diffusion_model.out.0.weight");
        var inBias = header.NameEndingWith("diffusion_model.input_blocks.0.0.bias");
        double Mean(float[]? v) => v is { Length: > 0 } ? v.Average(x => (double)x) : double.NaN;
        double Spread(float[]? v)
        {
            if (v is not { Length: > 1 }) return double.NaN;
            var m = v.Average(x => (double)x);
            return Math.Sqrt(v.Average(x => (x - m) * (x - m)));
        }
        var readings = new Readings(
            clipG is null ? double.NaN : Mean(header.Values(clipG)),
            outNorm is null ? double.NaN : Mean(header.Values(outNorm)),
            inBias is null ? double.NaN : Spread(header.Values(inBias)));
        if (header.FilePath.Length > 0) _readings[header.FilePath] = (stamp.Item1, stamp.Item2, readings);
        return readings;
    }

    private static readonly Regex PonyName = new(@"pony|pdxl", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex IllustriousName = new(@"illustrious|illu(?!sion|min)|noob", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AnimeName = new(@"animagine|kohaku|anything|counterfeit|bluepencil|blue.pencil",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static PromptStyle? ByName(string name) =>
        PonyName.IsMatch(name) ? Pony
        : IllustriousName.IsMatch(name) ? Illustrious
        : AnimeName.IsMatch(name) ? AnimeTags
        : null;

    /// <summary>
    /// True for a v-prediction checkpoint (NoobAI v-pred and its merges): those files carry an empty "v_pred" part, and
    /// the engine must be told (<c>--prediction v</c>), or every picture comes out grey or burnt.
    /// </summary>
    public static bool IsVPrediction(string path, ModelHeader? header) =>
        header is not null && (header.Tensors.ContainsKey("v_pred") || header.MetaText("modelspec.prediction_type") is "v" or "v_prediction")
        || Regex.IsMatch(System.IO.Path.GetFileNameWithoutExtension(path), @"v-?_?pred", RegexOptions.IgnoreCase);

    // ── The person's choice ────────────────────────────────────────────────

    /// <summary>The style to use for a model: the person's choice for that file when there is one, else what the file says.</summary>
    public static PromptStyle For(ModelArchInfo info, string fileName, AppSettings settings) =>
        settings.PromptStyleChoices.TryGetValue(fileName, out var key) && ByKey(key) is { } chosen ? chosen : info.Style;

    /// <summary><paramref name="info"/> with the style the person chose for this file (or the detected one).</summary>
    public static ModelArchInfo Apply(ModelArchInfo info, string fileName, AppSettings settings) =>
        For(info, fileName, settings) is var style && !ReferenceEquals(style, info.Style) ? info with { Style = style } : info;

    // ── Writing tags ───────────────────────────────────────────────────────

    /// <summary>How many tags a description may have (after the quality words): CLIP reads about 75 word pieces at a time.</summary>
    public static int TagLimit(ModelArchInfo info) => info.Arch == ModelArch.Anima ? 30 : 25;

    internal static IReadOnlyList<string> SplitTags(string text) =>
        text.Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// A written tag list made tidy: the quality words first (once), then the tags lowercase with spaces instead of
    /// underscores (score_, rating_ and source_ words keep theirs, as the models were trained), no numbering, no
    /// brackets or braces (no model reads braces: they come from NovelAI and add-ons), no sentences that slipped in, no
    /// repeats, at most <paramref name="largest"/> tags. Null when nothing usable is left.
    /// </summary>
    public static string? CleanTags(string? text, PromptStyle style, int largest)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Regex.Replace(text, @"[*`#>{}\[\]]+", "");
        t = Regex.Replace(t, @"^\s*(tags|prompt|description)\s*:\s*", "", RegexOptions.IgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var quality = style.QualityWords.ToList();
        foreach (var q in quality) seen.Add(q);
        var tags = new List<string>();
        foreach (var raw in Regex.Split(t, @"[,;\n]+"))
        {
            var tag = Regex.Replace(raw.Trim(), @"^(\d+[.)]|[-•])\s*", "");
            tag = tag.Trim().Trim('.', '"', '\'', '“', '”', ':').Trim();
            if (tag.Length == 0) continue;
            if (!Regex.IsMatch(tag, @"^(score|rating|source)_", RegexOptions.IgnoreCase)) tag = tag.Replace('_', ' ');
            tag = Regex.Replace(tag, @"\s+", " ").ToLowerInvariant();
            if (tag.Split(' ').Length > 6) continue;   // a sentence, not a tag
            if (seen.Add(tag)) tags.Add(tag);
        }
        if (tags.Count == 0) return null;
        return string.Join(", ", quality.Concat(tags.Take(largest)));
    }
}

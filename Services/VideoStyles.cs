using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Styles (LoRAs) for the Video Studio, from the LoRA folder the Lightbox uses. Only the file's
/// header is read (never the weights): its layer shapes say which Wan model it was made for,
/// so the studio offers just the styles that fit the model a tab is using. Picture LoRAs
/// (SD, SDXL, FLUX...) aren't video styles and are left out.
/// </summary>
public static class VideoStyles
{
    public enum Kind { Look, CameraMove, SpeedUp }

    /// <summary>
    /// One style. <see cref="Dim"/> is the width of the Wan model it was made for (1536, 3072 or 5120).
    /// Wan 2.2 14B styles come in two halves; <see cref="HighNoiseFile"/> is the high noise one.
    /// <see cref="Steps"/> is how many steps a speed-up style is made for (0 for other kinds).
    /// </summary>
    public sealed record Style(string File, string Name, Kind Kind, int Dim, string HighNoiseFile, int Steps)
    {
        /// <summary>Wan styles fit Wan models of the same width only (LTX or Hunyuan can share a width by chance).</summary>
        public bool Fits(VideoModels.Model model) => model.IsWan && model.Dim == Dim;
    }

    /// <summary>Which model a width belongs to, for "Made for ..." notes.</summary>
    public static string FamilyName(int dim) => dim switch
    {
        3072 => "Wan 2.2 5B",
        5120 => "the Wan 14B models",
        1536 => "Wan 2.1 1.3B",
        _ => "another model",
    };

    /// <summary>The Wan styles in the LoRA folder (file names are relative to it).</summary>
    public static IReadOnlyList<Style> Find(AppSettings s)
    {
        var folder = s.LoraModelsFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return [];
        List<(string Rel, int Dim)> wan;
        try
        {
            wan = Directory.EnumerateFiles(folder, "*.safetensors", SearchOption.AllDirectories)
                .Select(f => (Rel: Path.GetRelativePath(folder, f), Dim: WanDim(f)))
                .Where(x => x.Dim > 0)
                .OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return []; }

        var styles = new List<Style>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, dim) in wan)
        {
            if (used.Contains(rel)) continue;
            var file = Path.GetFileName(rel);
            string high = "";
            string main = rel;
            if (IsHalf(file, out bool isHigh))
            {
                // Wan 2.2 14B pairs: one style made of a high and a low noise file
                var key = PairKey(file);
                var partner = wan.FirstOrDefault(x => !string.Equals(x.Rel, rel, StringComparison.OrdinalIgnoreCase)
                                                      && IsHalf(Path.GetFileName(x.Rel), out _) && PairKey(Path.GetFileName(x.Rel)) == key);
                if (partner.Rel is not null)
                {
                    used.Add(partner.Rel);
                    main = isHigh ? partner.Rel : rel;
                    high = isHigh ? rel : partner.Rel;
                }
            }
            used.Add(rel);
            var kind = KindOf(file);
            styles.Add(new Style(main, NiceName(file), kind, dim, high, kind == Kind.SpeedUp ? SpeedSteps(file) : 0));
        }
        return styles;
    }

    // ── Reading the header ──────────────────────────────────────────────────

    /// <summary>
    /// The width of the Wan model a LoRA file was made for, or 0 when it isn't a Wan LoRA.
    /// A Wan LoRA's attention layers ("blocks.N.self_attn.q") take the model's width as input.
    /// </summary>
    public static int WanDim(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var lenBytes = new byte[8];
            if (fs.Read(lenBytes, 0, 8) != 8) return 0;
            long len = BitConverter.ToInt64(lenBytes, 0);
            if (len <= 2 || len > 64 * 1024 * 1024 || len > fs.Length - 8) return 0;
            var json = new byte[len];
            int read = 0;
            while (read < len) { int n = fs.Read(json, read, (int)len - read); if (n <= 0) return 0; read += n; }
            using var doc = JsonDocument.Parse(json);
            foreach (var t in doc.RootElement.EnumerateObject())
            {
                var key = t.Name.ToLowerInvariant();
                if (!key.Contains("blocks")) continue;
                bool attnQ = key.Contains("self_attn.q.") || key.Contains("self_attn_q.") || key.Contains("attn1.to_q.") || key.Contains("attn1_to_q.");
                bool down = key.Contains("lora_down") || key.Contains("lora_a") || key.Contains("lora.down");
                if (!attnQ || !down || t.Value.ValueKind != JsonValueKind.Object) continue;
                if (!t.Value.TryGetProperty("shape", out var shape) || shape.GetArrayLength() != 2) continue;
                int dim = shape[1].GetInt32();
                if (dim is 1536 or 3072 or 5120) return dim;
            }
        }
        catch { }
        return 0;
    }

    // ── Names ───────────────────────────────────────────────────────────────

    private static bool Has(string name, params string[] parts) => parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));

    public static Kind KindOf(string file)
    {
        if (Has(file, "lightx2v", "lightning", "causvid", "fastwan", "turbo", "distill", "4step", "4-step", "4_step", "8step", "8-step", "8_step", "accvid"))
            return Kind.SpeedUp;
        if (Has(file, "camera", "orbit", "zoom", "pan_", "_pan", "dolly", "crane", "rotat", "push", "tilt", "tracking", "drone", "motion", "spin"))
            return Kind.CameraMove;
        return Kind.Look;
    }

    private static int SpeedSteps(string file) =>
        Has(file, "8step", "8-step", "8_step", "8steps") ? 8 : Has(file, "6step", "6-step", "6_step") ? 6 : 4;

    private static bool IsHalf(string file, out bool high)
    {
        var n = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        high = Regex.IsMatch(n, @"(^|[_\-.])(high[_\-]?noise|high|hn)([_\-.]|$)");
        bool low = Regex.IsMatch(n, @"(^|[_\-.])(low[_\-]?noise|low|ln)([_\-.]|$)");
        return high || low;
    }

    private static string PairKey(string file) =>
        Regex.Replace(Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), @"(^|[_\-.])(high|low)([_\-]?noise)?(?=[_\-.]|$)|(^|[_\-.])(hn|ln)(?=[_\-.]|$)", "");

    /// <summary>"Wan2.2_5B_watercolor_style_lora_v2.safetensors" → "Watercolor style".</summary>
    public static string NiceName(string file)
    {
        var n = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[_\-]+", " ");   // words first, so \b sees them
        n = Regex.Replace(n, @"(?i)\b(wan\s*(2\.?[12])?|ti2v|t2v|i2v|flf2v|5b|14b|1\.3b|a14b|lora|loras|rank\d+|r\d+|bf16|fp16|fp8|fp32|e4m3fn|v\d+(\.\d+)*|high\s?noise|low\s?noise|high|low|hn|ln)\b", " ");
        n = Regex.Replace(n, @"[.]+", " ");
        n = Regex.Replace(n, @"\s+", " ").Trim();
        if (n.Length == 0) return Path.GetFileNameWithoutExtension(file);
        return char.ToUpperInvariant(n[0]) + n[1..];
    }
}

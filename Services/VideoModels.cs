using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Video models for "Bring to life", and the helper files each one needs. Video models live in their
/// own folder (<see cref="AppSettings.VideoModelsFolder"/>, or a "Video" folder next to the picture
/// models); their text encoder and VAE come from the same folders the Lightbox uses.
/// So far TalkBuddy knows the Wan family (2.1 and 2.2), tested with Wan 2.2 TI2V 5B on an RTX 5070.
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

    /// <summary>What a video model needs, and the files found for it.</summary>
    public sealed record Plan(string ModelPath, string Family, string Vae, string TextEncoder,
        int FrameStep, double Fps, int LongSide, int Steps, double Cfg, double FlowShift, string Missing)
    {
        public bool Ready => Missing.Length == 0;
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

        string Pick(string folder, Func<string, bool> match)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return "";
                return Directory.GetFiles(folder).Where(f => match(Path.GetFileName(f)))
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "";
            }
            catch { return ""; }
        }
        static bool Has(string n, params string[] parts) => parts.Any(p => n.Contains(p, StringComparison.OrdinalIgnoreCase));

        // Wan 2.2 TI2V 5B has its own VAE; every other Wan model uses the Wan 2.1 VAE.
        var vae = ti2v5b
            ? Pick(s.VaeModelsFolder, n => Has(n, "wan2.2", "wan_2.2", "wan22") && Has(n, "vae"))
            : Pick(s.VaeModelsFolder, n => Has(n, "wan2.1", "wan_2.1", "wan21") && Has(n, "vae"));
        var te = Pick(s.TextEncodersFolder, n => Has(n, "umt5"));

        var missing = new List<string>();
        if (vae.Length == 0) missing.Add(ti2v5b ? "the Wan 2.2 VAE (wan2.2_vae.safetensors)" : "the Wan 2.1 VAE (wan_2.1_vae.safetensors)");
        if (te.Length == 0) missing.Add("the UMT5-XXL text encoder (for example umt5-xxl-encoder-Q8_0.gguf)");

        return new Plan(modelPath, ti2v5b ? "Wan 2.2 TI2V 5B" : "Wan", vae, te,
            FrameStep: 4, Fps: 16, LongSide: ti2v5b ? 704 : 832, Steps: 20, Cfg: ti2v5b ? 6.0 : 5.0, FlowShift: 3.0,
            Missing: string.Join(" and ", missing));
    }

    /// <summary>Frames for a clip of about <paramref name="seconds"/>, aligned to the model's 4n+1 rule.</summary>
    public static int FramesFor(double seconds, Plan plan)
    {
        int raw = (int)Math.Round(seconds * plan.Fps);
        int n = (int)Math.Ceiling((raw - 1) / (double)plan.FrameStep);
        return Math.Max(plan.FrameStep + 1, n * plan.FrameStep + 1);
    }

    /// <summary>Output size keeping the picture's shape, longer side <paramref name="longSide"/>, multiples of 32.</summary>
    public static (int Width, int Height) SizeFor(int srcW, int srcH, int longSide)
    {
        if (srcW <= 0 || srcH <= 0) return (longSide, longSide);
        double k = longSide / (double)Math.Max(srcW, srcH);
        static int R32(double v) => Math.Max(256, (int)Math.Round(v / 32.0) * 32);
        return (R32(srcW * k), R32(srcH * k));
    }
}

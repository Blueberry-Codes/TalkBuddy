using System.Globalization;
using System.Text.RegularExpressions;
using SkiaSharp;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// "Enhance": RelayVSR (Apache-2.0; a Wan 2.2 5B model taught to restore video, plus its "flash" VAE) makes a picture
/// bigger and paints in real new detail (fur, skin, leaves, fabric), where an ESRGAN upscaler (<see cref="PictureUpscaler"/>)
/// only sharpens what is already there. It reads no description. The model and its VAE are found by their insides
/// (the safetensors "format" entry; the pair's scale from "upscale_factor"), in the upscaler folder or the VAE folder.
/// The built-in picture engine's sd-cli runs <see cref="Script"/>, TalkBuddy's copy of stable-diffusion.cpp's
/// relayvsr-x2-image-upscale.dgl. Measured on an RTX 5070 (12 GB): 512 px four times as big in 11 s, 1024 px in 16 s,
/// which needed about 14 GB (the NVIDIA driver lends system memory for the rest). Results stop at
/// <see cref="LargestResult"/>: a bigger picture is shrunk first, so its result still fits.
/// </summary>
public static class PictureEnhancer
{
    /// <summary>The online helper's ids for the four-times pair (Comfy-Org/RelayVSR).</summary>
    public const string ModelId = "relayvsr-x4";
    public const string VaeId = "relayvsr-vae-x4";
    public static readonly IReadOnlyList<string> DownloadIds = [ModelId, VaeId];

    /// <summary>The two files together (5,164,179,952 + 127,759,784 bytes).</summary>
    public const string DownloadSize = "about 5.3 GB";

    /// <summary>The longest side a result may have. Four times a 1024 picture (4096) already needs about 14 GB.</summary>
    public const int LargestResult = 4096;

    public enum PartKind { None, Model, Vae }

    /// <summary>A RelayVSR model and the VAE made for it; <see cref="Scale"/> is how many times as big it makes a picture.</summary>
    public sealed record Pair(string Model, string Vae, int Scale);

    private static readonly Regex ScaleRx = new(@"""upscale_factor""\s*:\s*(\d+)", RegexOptions.Compiled);

    /// <summary>What a file is, read from its insides (never its name): a RelayVSR model, its VAE, or neither.</summary>
    public static (PartKind Kind, int Scale) Look(string path)
    {
        if (!path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) || ModelHeader.Read(path) is not { } header)
            return (PartKind.None, 0);
        var format = header.MetaText("format");
        bool Starts(string a, string b) => format.StartsWith(a, StringComparison.OrdinalIgnoreCase) || format.StartsWith(b, StringComparison.OrdinalIgnoreCase);
        var kind = Starts("refvsr-wan", "relayvsr-wan") ? PartKind.Model
                 : Starts("refvsr-flash", "relayvsr-flash") ? PartKind.Vae
                 : PartKind.None;
        if (kind == PartKind.None) return (kind, 0);
        // The x2 files say "upscale_factor": 2 (and "-x2" in their format); the x4 model says nothing and is 4
        var m = ScaleRx.Match(header.MetaText("config"));
        int scale = m.Success && int.TryParse(m.Groups[1].Value, out var n) && n is (2 or 4) ? n
                  : format.Contains("-x2", StringComparison.OrdinalIgnoreCase) ? 2 : 4;
        return (kind, scale);
    }

    public static bool IsRelayVsr(string path) => Look(path).Kind != PartKind.None;

    /// <summary>Where RelayVSR is looked for: the upscaler folder (the online helper saves it there), then the VAE folder.</summary>
    public static IReadOnlyList<string> Folders(AppSettings s) =>
        new[] { PictureUpscaler.Folder(s), s.VaeModelsFolder }
            .Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The pair to use: four times before two (it also makes twice-as-big pictures, by halving). Null when there's none.</summary>
    public static Pair? Find(AppSettings s)
    {
        var models = new List<(string Path, int Scale)>();
        var vaes = new List<(string Path, int Scale)>();
        foreach (var folder in Folders(s))
        {
            string[] files;
            try
            {
                if (!Directory.Exists(folder)) continue;
                files = Directory.GetFiles(folder, "*.safetensors");
            }
            catch { continue; }
            foreach (var file in files.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var (kind, scale) = Look(file);
                if (kind == PartKind.Model) models.Add((file, scale));
                else if (kind == PartKind.Vae) vaes.Add((file, scale));
            }
        }
        foreach (var scale in new[] { 4, 2 })
        {
            var model = models.FirstOrDefault(m => m.Scale == scale).Path;
            var vae = vaes.FirstOrDefault(v => v.Scale == scale).Path;
            if (model is not null && vae is not null) return new Pair(model, vae, scale);
        }
        return null;
    }

    /// <summary>What's there when there's no pair: "", or which half is missing (for the hint).</summary>
    public static string MissingHalf(AppSettings s)
    {
        bool model = false, vae = false;
        foreach (var folder in Folders(s))
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.GetFiles(folder, "*.safetensors"))
                {
                    var kind = Look(file).Kind;
                    model |= kind == PartKind.Model;
                    vae |= kind == PartKind.Vae;
                }
            }
            catch { }
        }
        return model && !vae ? "its VAE (relayvsr_flash_vae)" : vae && !model ? "the RelayVSR model itself" : "";
    }

    /// <summary>The sizes a pair can make: twice (a four-times pair's picture halved, still sharper) and, for a four-times pair, four times.</summary>
    public static IReadOnlyList<int> Factors(Pair pair) => pair.Scale >= 4 ? [2, 4] : [2];

    /// <summary>True when a picture this size can be made <paramref name="factor"/> times as big: the result fits <see cref="LargestResult"/>.</summary>
    public static bool Fits(int width, int height, int factor) =>
        width > 0 && height > 0 && Math.Max(width, height) * factor <= LargestResult;

    /// <summary>The size RelayVSR is given: the picture itself, or shrunk so that its result (scale times as big) fits <see cref="LargestResult"/>.</summary>
    public static (int Width, int Height) InputSize(int width, int height, int scale)
    {
        int most = LargestResult / scale, side = Math.Max(width, height);
        if (side <= most) return (width, height);
        double k = (double)most / side;
        return (Math.Max(1, (int)Math.Round(width * k)), Math.Max(1, (int)Math.Round(height * k)));
    }

    /// <summary>
    /// Graphics memory a run needs for a result this size (before any halving), from the RTX 5070: about 7 GB plus
    /// 0.43 GB per million pixels (8.8 GB at 2048 × 2048, 14 GB at 4096 × 4096).
    /// </summary>
    public static long NeedBytes(int width, int height) => (long)(7.0e9 + 0.43e3 * width * (double)height);

    /// <summary>Why a picture can't be enhanced at this size.</summary>
    public static string TooBig(int width, int height, int factor) =>
        $"This picture is already big ({width} × {height}). Enhance makes pictures up to {LargestResult} px across, so "
        + (factor == 4 ? $"four times as big works up to {LargestResult / 4} px. Try twice as big." : $"twice as big works up to {LargestResult / 2} px.");

    /// <summary>Why Enhance can't run on this computer yet (no picture engine), or null. An engine too old for scripts is found when it runs.</summary>
    public static string? WhyCantRun() => RunForChecks is null && PictureUpscaler.EngineTool() is null ? NeedsEngine : null;

    public const string NeedsEngine = "Enhance needs the picture engine. Get it from the online helper's Picture engine card.";
    public const string EngineTooOld = "Enhance needs a newer picture engine. The online helper's Picture engine card can get one (Check for newer).";

    // ── Running it ──────────────────────────────────────────────────────────

    /// <summary>Runs RelayVSR: the prepared picture in, its bigger PNG out. The checks swap in their own (never the card).</summary>
    internal static Func<Job, Task>? RunForChecks { get; set; }

    /// <summary>One run. <see cref="Detail"/> is RelayVSR's own "detail" (0.1 to 1: how much new texture it paints in).</summary>
    internal sealed record Job(Pair Pair, string Picture, string Output, double Detail,
        IProgress<(double Fraction, string Stage)>? Progress, CancellationToken Ct);

    /// <summary>
    /// Makes <paramref name="picture"/> <paramref name="factor"/> times as big (one of <see cref="Factors"/>) with new detail
    /// and saves it as a PNG at <paramref name="saveTo"/>. Progress goes from 0 to 1 with a word on what it's doing.
    /// Throws with a plain reason when it can't (too big, no engine, the card ran out of memory, the engine failed).
    /// </summary>
    public static async Task<(int Width, int Height)> EnhanceAsync(string picture, Pair pair, int factor, double detail, string saveTo,
        IProgress<(double Fraction, string Stage)>? progress, CancellationToken ct)
    {
        if (!Factors(pair).Contains(factor)) throw new ArgumentOutOfRangeException(nameof(factor));
        var size = ImageGenService.ReadImageSize(picture) ?? throw new InvalidOperationException("That picture couldn't be read.");
        if (!Fits(size.Width, size.Height, factor)) throw new InvalidOperationException(TooBig(size.Width, size.Height, factor));
        var (inW, inH) = InputSize(size.Width, size.Height, pair.Scale);

        var work = PictureUpscaler.WorkFolder();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var source = Path.Combine(work, $"enhance-{stamp}-in.png");
        var output = Path.Combine(work, $"enhance-{stamp}-out.png");
        var script = Path.Combine(work, $"enhance-{stamp}.dgl");
        try
        {
            progress?.Report((0.01, "Getting the picture ready…"));
            await Task.Run(() => PictureUpscaler.WriteUprightPng(picture, source, Math.Max(inW, inH)), ct);
            var job = new Job(pair, source, output, Math.Clamp(detail, 0.1, 1.0), progress, ct);
            if (RunForChecks is { } fake) await fake(job);
            else await RunEngineAsync(job, script);
            ct.ThrowIfCancellationRequested();

            progress?.Report((0.85, "Saving…"));
            return await Task.Run(() =>
            {
                using var made = SKBitmap.Decode(output) ?? throw new InvalidOperationException("RelayVSR didn't make a picture.");
                if (made.Width <= inW || made.Height <= inH)
                    throw new InvalidOperationException("RelayVSR gave the picture back without making it bigger.");
                int w = size.Width * factor, h = size.Height * factor;
                PictureUpscaler.SavePng(made, w, h, saveTo);
                return (w, h);
            }, ct);
        }
        finally
        {
            foreach (var file in new[] { source, output, script, saveTo + ".part" })
                try { File.Delete(file); } catch { }
        }
    }

    private static async Task RunEngineAsync(Job job, string scriptPath)
    {
        var cli = PictureUpscaler.EngineTool() ?? throw new InvalidOperationException(NeedsEngine);
        if (!await Task.Run(() => EngineHelp.Knows(cli, "dgl"), job.Ct)) throw new InvalidOperationException(EngineTooOld);
        await File.WriteAllTextAsync(scriptPath, Script, job.Ct);
        var args = new List<string>
        {
            "-M", "dgl", "--script", scriptPath,
            "--dgl-arg", "dit_path=" + job.Pair.Model,
            "--dgl-arg", "vae_path=" + job.Pair.Vae,
            "--dgl-arg", "input_path=" + job.Picture,
            "--dgl-arg", "output_path=" + job.Output,
            // Always with a decimal point: the script's "detail" is a number with one
            "--dgl-arg", "detail=" + job.Detail.ToString("0.0#", CultureInfo.InvariantCulture),
        };
        // The bar only goes forward: the engine's lines move it on, and a timer creeps it along while RelayVSR samples
        var gate = new object();
        double shown = 0;
        string doing = "";
        void Show(double fraction, string stage)
        {
            lock (gate)
            {
                if (fraction <= shown) return;
                (shown, doing) = (fraction, stage);
            }
            job.Progress?.Report((fraction, stage));
        }
        using var creeping = new CancellationTokenSource();
        var creep = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            try
            {
                while (await timer.WaitForNextTickAsync(creeping.Token))
                {
                    double now; string stage;
                    lock (gate) (now, stage) = (shown, doing);
                    Show(Creep(now), stage);
                }
            }
            catch (OperationCanceledException) { }
        });
        string log; int exitCode;
        try
        {
            (log, exitCode) = await PictureUpscaler.RunToolAsync(cli, args, line =>
            {
                if (StageOf(line) is { } stage) Show(stage.Fraction, stage.Stage);
                return IsBar(line);
            }, job.Ct);
        }
        finally
        {
            creeping.Cancel();
            await creep;
        }
        if (job.Ct.IsCancellationRequested) return;
        if (exitCode == 0 && File.Exists(job.Output)) return;
        try { File.Delete(job.Output); } catch { }
        if (PictureUpscaler.LooksOutOfMemory(log))
            throw new InvalidOperationException("The graphics card ran out of memory. Try twice as big or a smaller picture, or close programs that use the card.");
        throw new InvalidOperationException("RelayVSR stopped: " + PictureUpscaler.LastError(log));
    }

    // The engine's redrawn bars: "  |#####    |  201/1133 -   3.44GB/s"
    private static readonly Regex Bar = new(@"\|\s*(\d+)/(\d+) -", RegexOptions.Compiled);

    private static bool IsBar(string line) => Bar.IsMatch(line);

    // Measured (1024 px four times, 15 s): sampling ends about halfway, the decode a few seconds later, then the engine
    // and TalkBuddy each write the big picture
    private const double SamplingFrom = 0.08, SamplingTo = 0.55;

    /// <summary>How far a run is, from one line of the engine's output: a fraction and what it's doing, or null.</summary>
    internal static (double Fraction, string Stage)? StageOf(string line)
    {
        if (line.Contains("Detected model family", StringComparison.Ordinal)) return (0.03, "Loading RelayVSR…");
        if (line.Contains("sampling started", StringComparison.Ordinal)) return (SamplingFrom, "Adding detail…");
        if (line.Contains("sample completed", StringComparison.Ordinal)) return (SamplingTo, "Painting in the new detail…");
        if (line.Contains("relayvsr::decode completed", StringComparison.Ordinal)) return (0.70, "Saving…");
        return null;
    }

    /// <summary>
    /// The next half second's bar while RelayVSR samples: it prints nothing then (on the card its weights load during this
    /// step too, without a bar), so the bar creeps a twelfth of the way left toward <see cref="SamplingTo"/>, moving
    /// without claiming to be further on. Outside sampling it stays put.
    /// </summary>
    internal static double Creep(double shown) => shown >= SamplingFrom && shown < SamplingTo ? shown + (SamplingTo - shown) / 12 : shown;

    /// <summary>
    /// TalkBuddy's copy of stable-diffusion.cpp's relayvsr-x2-image-upscale.dgl example (MIT), for one picture: it
    /// loads the picture as 3 channels (a 4-channel PNG is refused: "video frames must be U8 [3, width, height, frames]")
    /// and passes "detail" on. The model pair sets the scale. Tried on master-1206 (sizes from 128 to 1024 px, odd ones
    /// too, and folders with spaces, accents and CJK letters).
    /// </summary>
    internal const string Script = """
        # version: 0.0.0
        # RelayVSR on one picture (TalkBuddy's copy of stable-diffusion.cpp's relayvsr-x2-image-upscale.dgl).
        # TalkBuddy passes every path with --dgl-arg; the model pair sets the scale (2x or 4x).

        var {
            dit_path = "relayvsr.safetensors"
            vae_path = "relayvsr_flash_vae.safetensors"

            input_path = "input.png"
            output_path = "output.png"

            seed = 42
            window_size = 16
            detail = 1.0

            sampler = "euler"
        }

        fn keyframe_indices(frames, stride) {
            count = tensor::shape(frames)[3]
            last = count - 1
            regular = tensor::arange(0, last, step = stride)
            return tensor::concat([regular, tensor::vector([last], dtype = "i64")], axis = 0)
        }

        fn upscale_window(frames, dit, flash, rng, window_size, sampler, detail) {
            indices = keyframe_indices(frames, stride = window_size - 1)
            keyframes = tensor::index_select(frames, axis = 3, indices = indices)
            positive = { crossattn = relayvsr::positive_embedding(dit), lq_frames = keyframes }
            base = tensor::zeros(relayvsr::latent_shape(dit, keyframes))
            noise = tensor::randn_like(base, rng = rng)
            sigmas = tensor::vector([1.0, 0.0])
            positive_predictor = predictor(dit, positive)
            latent = sample(noise, sigmas, predict = positive_predictor, method = sampler, rng = rng)
            return relayvsr::decode(flash, latent, frames, keyframe_indices = indices, detail = detail)
        }

        fn main() {
            dit = load_dit(dit_path)
            flash = load_vae(vae_path)
            image = image::load(input_path, channels = 3)
            frames = tensor::unsqueeze(image, axis = 3)
            rng = make_rng("cuda", seed = seed)
            windows = video::split_windows(frames, size = window_size, overlap = 1)
            enhanced = map(windows, process = upscale_window, dit = dit, flash = flash, rng = rng, window_size = window_size, sampler = sampler, detail = detail)
            pixels = video::join_windows(enhanced, overlap = 1)
            image::save(output_path, pixels[:, :, :, 0])
            return { video = pixels }
        }
        """;
}

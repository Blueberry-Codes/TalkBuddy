using System.Globalization;
using SkiaSharp;
using TalkBuddy.Helpers;

namespace TalkBuddy.Services;

/// <summary>
/// "Enhance" for a Video Studio take: RelayVSR (the same pair as <see cref="PictureEnhancer"/>) makes every frame bigger
/// and paints in real new detail, and the clip keeps its own sound. RelayVSR works through a clip in windows of
/// <see cref="Window"/> frames that share one frame with the next. The engine reads at most 256 MiB of frames at a time
/// and keeps the whole result in memory, so TalkBuddy cuts the clip into parts made of whole windows (each part shares
/// its first frame with the last part, as the windows do), runs <see cref="Script"/> on each part, and joins them:
/// the same windows the engine would make on its own, with memory that doesn't grow with the clip.
/// Measured on an RTX 5070 (12 GB) with a 768 × 512 LTX clip of 49 frames: four times as big in 38 s.
/// </summary>
public static class ClipEnhancer
{
    /// <summary>RelayVSR's window: 15 new frames and one shared with the next window (the engine's own example uses 16).</summary>
    public const int Window = 16;

    /// <summary>The biggest frame a result may have: no side over 4096 px, and no more pixels than 4096 × 2304 (what an MP4 can hold).</summary>
    public const int LargestSide = PictureEnhancer.LargestResult;
    public const long LargestArea = 4096L * 2304;

    /// <summary>Enhanced pixels one part may hold (the engine keeps them all, and then a joined copy).</summary>
    internal static long PartBytes { get; set; } = 1L << 30;

    /// <summary>True when a clip with frames this size can be made <paramref name="factor"/> times as big.</summary>
    public static bool Fits(int width, int height, int factor) =>
        width > 0 && height > 0 && Math.Max(width, height) * factor <= LargestSide && (long)width * height * factor * factor <= LargestArea;

    /// <summary>The sizes a take can be made, of the pair's <see cref="PictureEnhancer.Factors"/>.</summary>
    public static IReadOnlyList<int> FactorsFor(PictureEnhancer.Pair pair, int width, int height) =>
        PictureEnhancer.Factors(pair).Where(f => Fits(width, height, f)).ToList();

    /// <summary>
    /// The frame size RelayVSR is given: the clip's own, or shrunk (to even sizes) so that its result, the pair's scale
    /// times as big, still fits. Twice as big with a four-times pair is made four times as big and then halved.
    /// </summary>
    public static (int Width, int Height) InputSize(int width, int height, int scale)
    {
        double k = Math.Min(1.0, Math.Min((double)LargestSide / (Math.Max(width, height) * scale),
                                          Math.Sqrt(LargestArea / ((double)width * height * scale * scale))));
        if (k >= 1.0) return (width, height);
        return (Math.Max(2, (int)(width * k) & ~1), Math.Max(2, (int)(height * k) & ~1));
    }

    /// <summary>How many frames go in one part: whole windows, up to <see cref="PartBytes"/> of enhanced pixels.</summary>
    internal static int PartFrames(int outWidth, int outHeight)
    {
        long perWindow = (long)outWidth * outHeight * 3 * (Window - 1);
        int windows = (int)Math.Clamp(PartBytes / Math.Max(1, perWindow), 1, 64);
        return windows * (Window - 1) + 1;
    }

    /// <summary>The parts of a clip of <paramref name="frames"/> frames: first and last frame of each, each part starting on the one before's last.</summary>
    internal static List<(int First, int Last)> Parts(int frames, int perPart)
    {
        var parts = new List<(int, int)>();
        if (frames <= 0) return parts;
        int first = 0;
        while (true)
        {
            int last = Math.Min(frames - 1, first + Math.Max(2, perPart) - 1);
            parts.Add((first, last));
            if (last >= frames - 1) return parts;
            first = last;
        }
    }

    /// <summary>The windows RelayVSR samples in a part of this many frames.</summary>
    internal static int WindowsIn(int frames) => Math.Max(1, (frames - 1 + Window - 2) / (Window - 1));

    /// <summary>Why a clip can't be enhanced on this computer yet (no picture engine), or null.</summary>
    public static string? WhyCantRun() => RunForChecks is null ? PictureEnhancer.WhyCantRun() : null;

    /// <summary>The checks run a part with this instead of the engine (never the graphics card).</summary>
    internal static Func<PartJob, Task>? RunForChecks { get; set; }

    /// <summary>One part: an AVI of frames in, an AVI of bigger frames out.</summary>
    internal sealed record PartJob(PictureEnhancer.Pair Pair, string Input, string Output, double Detail, Action<string> Line, CancellationToken Ct);

    /// <summary>What a finished clip is: its frame size, frame count and frame rate.</summary>
    public sealed record Result(int Width, int Height, int Frames, double Fps);

    /// <summary>
    /// Makes the clip at <paramref name="clipPath"/> (an AVI or animated WebP) <paramref name="factor"/> times as big with
    /// new detail, and saves it as an AVI (JPEG frames, with the clip's sound when it has some) at <paramref name="saveTo"/>.
    /// Progress goes from 0 to 1 with a word on what it's doing. Throws with a plain reason when it can't.
    /// </summary>
    public static async Task<Result> EnhanceAsync(string clipPath, PictureEnhancer.Pair pair, int factor, double detail, string saveTo,
        IProgress<(double Fraction, string Stage)>? progress, CancellationToken ct)
    {
        if (!PictureEnhancer.Factors(pair).Contains(factor)) throw new ArgumentOutOfRangeException(nameof(factor));
        progress = OnlyForward(progress);
        progress?.Report((0.01, "Getting the clip ready…"));
        var source = await Task.Run(() => ReadClip(clipPath), ct);
        if (!Fits(source.Width, source.Height, factor))
            throw new InvalidOperationException(factor == 4
                ? $"This clip is too big to make four times as big ({source.Width} × {source.Height}). Try twice as big."
                : $"This clip is already big ({source.Width} × {source.Height}), too big to make twice as big.");
        int outW = source.Width * factor, outH = source.Height * factor;
        var (inW, inH) = InputSize(source.Width, source.Height, pair.Scale);
        var parts = Parts(source.Frames.Count, PartFrames(inW * pair.Scale, inH * pair.Scale));
        int totalWindows = parts.Sum(p => WindowsIn(p.Last - p.First + 1));

        var work = PictureUpscaler.WorkFolder();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var script = Path.Combine(work, $"enhance-{stamp}-clip.dgl");
        var made = new List<byte[]>(source.Frames.Count);
        var cli = RunForChecks is null ? await ReadyEngineAsync(ct) : null;
        try
        {
            if (cli is not null) await File.WriteAllTextAsync(script, Script, ct);
            // Windows done so far (the engine's lines count them) and whether RelayVSR has started on the first one
            int windowsDone = 0;
            bool sampling = false;
            (double, string) Now() => sampling ? Progress(Volatile.Read(ref windowsDone), totalWindows, source.Frames.Count) : (0.03, "Loading RelayVSR…");
            for (int i = 0; i < parts.Count; i++)
            {
                var (first, last) = parts[i];
                var input = Path.Combine(work, $"enhance-{stamp}-part{i}-in.avi");
                var output = Path.Combine(work, $"enhance-{stamp}-part{i}-out.avi");
                try
                {
                    await Task.Run(() => WritePart(source, first, last, inW, inH, input), ct);
                    int doneBefore = windowsDone, inPart = WindowsIn(last - first + 1);
                    void Line(string line)
                    {
                        if (line.Contains("relayvsr::decode completed", StringComparison.Ordinal))
                            Volatile.Write(ref windowsDone, Math.Min(doneBefore + inPart, Volatile.Read(ref windowsDone) + 1));
                        else if (line.Contains("sampling started", StringComparison.Ordinal)) sampling = true;
                        else return;
                        progress?.Report(Now());
                    }
                    progress?.Report(Now());
                    var job = new PartJob(pair, input, output, Math.Clamp(detail, 0.1, 1.0), Line, ct);
                    if (RunForChecks is { } fake) await fake(job);
                    else await RunPartAsync(cli!, job, script, Now, progress);
                    ct.ThrowIfCancellationRequested();
                    sampling = true;
                    Volatile.Write(ref windowsDone, doneBefore + inPart);

                    // Part after part: the shared first frame was already added with the part before
                    var frames = await Task.Run(() => ReadPart(output, last - first + 1, inW, inH), ct);
                    var keep = i == 0 ? frames : frames.Skip(1).ToList();
                    made.AddRange(await Task.Run(() => FitFrames(keep, outW, outH), ct));
                }
                finally
                {
                    foreach (var file in new[] { input, output })
                        try { File.Delete(file); } catch { }
                }
            }

            progress?.Report((0.96, "Saving…"));
            var clip = new AviClip
            {
                Width = outW, Height = outH, Fps = source.Fps, Frames = made,
                Sound = source.Sound, SampleRate = source.SampleRate, Channels = source.Channels,
            };
            await Task.Run(() =>
            {
                var part = saveTo + ".part";
                File.WriteAllBytes(part, clip.Write());
                File.Move(part, saveTo, overwrite: true);
            }, ct);
            return new Result(outW, outH, made.Count, source.Fps);
        }
        finally
        {
            foreach (var file in new[] { script, saveTo + ".part" })
                try { File.Delete(file); } catch { }
        }
    }

    // The engine's lines and the creep between them both move the bar: it only ever goes forward
    private static IProgress<(double Fraction, string Stage)>? OnlyForward(IProgress<(double Fraction, string Stage)>? inner)
    {
        if (inner is null) return null;
        var gate = new object();
        double shown = 0;
        return new Callback(p =>
        {
            lock (gate)
            {
                if (p.Fraction < shown) p = (shown, p.Stage);
                shown = p.Fraction;
            }
            inner.Report(p);
        });
    }

    private sealed class Callback(Action<(double Fraction, string Stage)> act) : IProgress<(double Fraction, string Stage)>
    {
        public void Report((double Fraction, string Stage) value) => act(value);
    }

    // The bar: windows done out of all of them, between 5% and 92% (getting ready before, joining and saving after)
    private static (double, string) Progress(int windowsDone, int totalWindows, int frames)
    {
        double share = (double)windowsDone / Math.Max(1, totalWindows);
        int framesDone = Math.Min(frames, windowsDone * (Window - 1) + 1);
        return (0.05 + 0.87 * share, windowsDone == 0 ? "Adding new detail…" : $"Adding new detail… frame {framesDone} of {frames}");
    }

    /// <summary>The clip as an AVI in memory (an animated WebP's frames become JPEGs) at its tidied frame rate (16, not 16.13).</summary>
    private static AviClip ReadClip(string path)
    {
        double fps = ClipExport.Tidy(ClipExport.FpsOf(path));
        var clip = AnimatedFrames.AsAvi(File.ReadAllBytes(path), (int)Math.Round(1000 / Math.Max(1, fps)));
        if (clip.Frames.Count == 0 || clip.Width <= 0 || clip.Height <= 0) throw new InvalidOperationException("That clip couldn't be read.");
        return new AviClip
        {
            Width = clip.Width, Height = clip.Height, Fps = fps, Frames = clip.Frames,
            Sound = clip.Sound, SampleRate = clip.SampleRate, Channels = clip.Channels,
        };
    }

    // One part's frames as a silent AVI, shrunk when RelayVSR's result would be too big otherwise
    private static void WritePart(AviClip source, int first, int last, int width, int height, string to)
    {
        var frames = source.Frames.GetRange(first, last - first + 1);
        if (width != source.Width || height != source.Height) frames = FitFrames(frames, width, height);
        File.WriteAllBytes(to, new AviClip { Width = width, Height = height, Fps = source.Fps, Frames = frames }.Write());
    }

    // The engine's AVI back: its frames, checked to be all there and bigger than what went in
    private static List<byte[]> ReadPart(string path, int expected, int inWidth, int inHeight)
    {
        if (!File.Exists(path)) throw new InvalidOperationException("RelayVSR didn't make a clip.");
        var clip = AviClip.Read(File.ReadAllBytes(path));
        if (clip.Frames.Count != expected)
            throw new InvalidOperationException($"RelayVSR gave back {clip.Frames.Count} frames instead of {expected}.");
        if (clip.Width <= inWidth || clip.Height <= inHeight)
            throw new InvalidOperationException("RelayVSR gave the clip back without making it bigger.");
        return clip.Frames;
    }

    /// <summary>JPEG frames at exactly <paramref name="width"/> × <paramref name="height"/>: as they are when they already are, otherwise resized (mipmaps, so halving stays sharp).</summary>
    internal static List<byte[]> FitFrames(List<byte[]> jpegs, int width, int height)
    {
        if (jpegs.Count == 0) return jpegs;
        using (var codec = SKCodec.Create(new MemoryStream(jpegs[0])))
            if (codec is not null && codec.Info.Width == width && codec.Info.Height == height) return jpegs;
        var fitted = new byte[jpegs.Count][];
        Parallel.For(0, jpegs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, i =>
        {
            using var frame = SKBitmap.Decode(jpegs[i]) ?? throw new InvalidOperationException("A frame couldn't be read.");
            using var sized = frame.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque),
                                           new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                              ?? throw new InvalidOperationException("A frame couldn't be resized.");
            using var image = SKImage.FromBitmap(sized);
            using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            fitted[i] = jpeg.ToArray();
        });
        return [.. fitted];
    }

    private static async Task<string> ReadyEngineAsync(CancellationToken ct)
    {
        var cli = PictureUpscaler.EngineTool() ?? throw new InvalidOperationException(PictureEnhancer.NeedsEngine);
        if (!await Task.Run(() => EngineHelp.Knows(cli, "dgl"), ct)) throw new InvalidOperationException(PictureEnhancer.EngineTooOld);
        return cli;
    }

    private static async Task RunPartAsync(string cli, PartJob job, string scriptPath, Func<(double, string)> now,
        IProgress<(double Fraction, string Stage)>? progress)
    {
        var args = new List<string>
        {
            "-M", "dgl", "--script", scriptPath,
            "--dgl-arg", "dit_path=" + job.Pair.Model,
            "--dgl-arg", "vae_path=" + job.Pair.Vae,
            "--dgl-arg", "input_path=" + job.Input,
            "--dgl-arg", "output_path=" + job.Output,
            "--dgl-arg", "detail=" + job.Detail.ToString("0.0#", CultureInfo.InvariantCulture),
        };
        // Between windows the engine prints nothing for several seconds: the bar creeps a little toward the next one
        using var creeping = new CancellationTokenSource();
        var creep = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            double extra = 0, from = -1;
            try
            {
                while (await timer.WaitForNextTickAsync(creeping.Token))
                {
                    var (fraction, stage) = now();
                    if (fraction != from) (from, extra) = (fraction, 0);
                    extra += (0.04 - extra) / 12;
                    progress?.Report((Math.Min(0.92, fraction + extra), stage));
                }
            }
            catch (OperationCanceledException) { }
        });
        string log; int exitCode;
        try
        {
            (log, exitCode) = await PictureUpscaler.RunToolAsync(cli, args, line =>
            {
                job.Line(line);
                return line.Contains("| ", StringComparison.Ordinal) && line.Contains(" - ", StringComparison.Ordinal);   // the redrawn bars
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
            throw new InvalidOperationException("The graphics card ran out of memory. Try twice as big, or close programs that use the card.");
        throw new InvalidOperationException("RelayVSR stopped: " + PictureUpscaler.LastError(log));
    }

    /// <summary>
    /// TalkBuddy's copy of stable-diffusion.cpp's relayvsr-x2-video-upscale.dgl example (MIT), for one part of a clip:
    /// the part's frames without sound (TalkBuddy puts the clip's own sound back), "detail" passed on, and the result
    /// saved as an AVI at the part's frame rate. The model pair sets the scale. Tried on master-1206 with a 49-frame
    /// LTX clip (768 × 512, four times as big in 38 s; windows of 6 took 58 s and the same memory).
    /// </summary>
    internal const string Script = """
        # version: 0.0.0
        # RelayVSR on part of a clip (TalkBuddy's copy of stable-diffusion.cpp's relayvsr-x2-video-upscale.dgl).
        # TalkBuddy passes every path with --dgl-arg; the model pair sets the scale (2x or 4x).

        var {
            dit_path = "relayvsr.safetensors"
            vae_path = "relayvsr_flash_vae.safetensors"

            input_path = "input.avi"
            output_path = "output.avi"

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
            clip = video::load(input_path, audio = false)
            frames = clip.video.frames
            rng = make_rng("cuda", seed = seed)
            windows = video::split_windows(frames, size = window_size, overlap = 1)
            enhanced = map(windows, process = upscale_window, dit = dit, flash = flash, rng = rng, window_size = window_size, sampler = sampler, detail = detail)
            pixels = video::join_windows(enhanced, overlap = 1)
            video::save(output_path, {frames = pixels, fps_num = clip.video.fps_num, fps_den = clip.video.fps_den})
            return { done = 1 }
        }
        """;
}

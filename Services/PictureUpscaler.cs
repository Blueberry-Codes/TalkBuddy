using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;
using StableDiffusion.NET;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// "Make it bigger": an ESRGAN upscaler (Real-ESRGAN x4plus unless the person adds another) enlarges a finished
/// picture with sharp new detail, where a plain resize only blurs. Hires Fix is different: it paints a new picture
/// bigger while it's being made. The upscaler always works at four times; "twice as big" is the four-times result
/// shrunk by half, which is still much sharper than a plain doubling.
/// Upscaler files live in their own folder (<see cref="Folder"/>); the online helper fetches Real-ESRGAN by
/// <see cref="DownloadId"/>. The built-in picture engine's <c>sd-cli</c> does the work (1024 px in 16-19 s on an
/// RTX 5070, ~700 MB of graphics memory; on the processor ~45 s for 256 px, so 10+ minutes for 1024); with the classic
/// picture engine, StableDiffusion.NET's upscaler does (1024 px twice as big in 27 s on the card).
/// </summary>
public static class PictureUpscaler
{
    /// <summary>The online helper's id for Real-ESRGAN x4plus (Comfy-Org's safetensors copy).</summary>
    public const string DownloadId = "esrgan-x4";

    /// <summary>The upscaler's own scale: every ESRGAN file the engine reads makes pictures four times as big.</summary>
    public const int ModelScale = 4;

    /// <summary>The longest side a result may have (and the upscaler's own four-times picture). Bigger is slow and huge.</summary>
    public const int LargestSide = 8192;

    /// <summary>The longest side a picture may have to be made bigger (its four-times picture must fit <see cref="LargestSide"/>).</summary>
    public const int LargestSource = LargestSide / ModelScale;

    private static readonly string[] Extensions = [".safetensors", ".pth", ".pt", ".gguf"];

    /// <summary>Where upscalers are read from: its own setting, else "Upscale" next to the picture models, else TalkBuddy's own folder.</summary>
    public static string Folder(AppSettings s)
    {
        if (!string.IsNullOrWhiteSpace(s.UpscaleModelsFolder)) return s.UpscaleModelsFolder;
        if (!string.IsNullOrWhiteSpace(s.ImageModelsFolder))
        {
            try
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(s.ImageModelsFolder.TrimEnd('\\', '/')));
                if (parent is not null) return Path.Combine(parent, "Upscale");
            }
            catch { }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Upscale");
    }

    /// <summary>The upscaler files in the folder, by name.</summary>
    public static IReadOnlyList<string> Find(AppSettings s)
    {
        var folder = Folder(s);
        try
        {
            if (!Directory.Exists(folder)) return [];
            return Directory.GetFiles(folder)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Where(f => !PictureEnhancer.IsRelayVsr(f))   // Enhance's model and VAE share the folder
                // A file the detective knows as something else (a chat model, picture model, text encoder, VAE...) is no
                // upscaler, whatever folder it's in; ESRGAN files are ones it doesn't know
                .Where(f => !PartDetective.Identify(f).Known)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return []; }
    }

    /// <summary>
    /// The upscaler to use: the one used last, else a general one (Real-ESRGAN x4plus over its anime version), else
    /// the first. Null when the folder has none.
    /// </summary>
    public static string? Pick(AppSettings s)
    {
        var found = Find(s);
        if (found.Count == 0) return null;
        var last = found.FirstOrDefault(f => Path.GetFileName(f).Equals(s.LastUpscalerName, StringComparison.OrdinalIgnoreCase));
        if (last is not null) return last;
        return found.FirstOrDefault(f => Path.GetFileName(f).Contains("x4plus", StringComparison.OrdinalIgnoreCase)
                                         && !Path.GetFileName(f).Contains("anime", StringComparison.OrdinalIgnoreCase))
               ?? found[0];
    }

    /// <summary>True when a picture this size can be made bigger (its four-times picture fits).</summary>
    public static bool Fits(int width, int height) => width > 0 && height > 0 && Math.Max(width, height) <= LargestSource;

    /// <summary>Runs the upscaler: picture in, its four-times PNG out. The checks swap in their own (never the card).</summary>
    internal static Func<Job, Task>? RunForChecks { get; set; }

    /// <summary>One run of the upscaler.</summary>
    internal sealed record Job(string Upscaler, string Picture, string Output, bool Classic, IProgress<double>? Progress,
        Action<string>? Note, CancellationToken Ct);

    /// <summary>
    /// Makes <paramref name="picture"/> <paramref name="factor"/> times as big (2 or 4) with <paramref name="upscaler"/>
    /// and saves it as a PNG at <paramref name="saveTo"/>. Progress goes from 0 to 1. Throws with a plain reason when it
    /// can't (the file isn't an upscaler, the picture is too big, the engine failed). <paramref name="note"/> hears
    /// about a slower way (the card was full, so the processor does it).
    /// </summary>
    public static async Task<(int Width, int Height)> MakeBiggerAsync(string picture, string upscaler, int factor, string saveTo,
        bool classic, IProgress<double>? progress, Action<string>? note, CancellationToken ct)
    {
        if (factor is not (2 or 4)) throw new ArgumentOutOfRangeException(nameof(factor));
        var size = ImageGenService.ReadImageSize(picture) ?? throw new InvalidOperationException("That picture couldn't be read.");
        if (!Fits(size.Width, size.Height))
            throw new InvalidOperationException($"This picture is already big ({size.Width} × {size.Height}). Pictures up to {LargestSource} px across can be made bigger.");

        var work = WorkFolder();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var source = Path.Combine(work, $"bigger-{stamp}-in.png");
        var output = Path.Combine(work, $"bigger-{stamp}-out.png");
        try
        {
            // The engine reads plain files: an upright PNG (phone photos are often stored sideways) without see-through parts
            await Task.Run(() => WriteUprightPng(picture, source), ct);
            var job = new Job(upscaler, source, output, classic, progress, note, ct);
            if (RunForChecks is { } fake) await fake(job);
            else if (classic) await RunClassicAsync(job);
            else await RunEngineAsync(job);
            ct.ThrowIfCancellationRequested();

            return await Task.Run(() =>
            {
                // Always saved again, even when already the right size: the engine's PNGs are about half as big again
                // as these (26 MB instead of 17 for a 4096 picture), and keeping its file saved only two seconds
                using var big = SKBitmap.Decode(output) ?? throw new InvalidOperationException("The upscaler didn't make a picture.");
                // The engine hands the picture back unchanged when it can't use the file, and says it saved it
                if (big.Width <= size.Width || big.Height <= size.Height)
                    throw new InvalidOperationException($"{Path.GetFileName(upscaler)} isn't an upscaler TalkBuddy can use. Real-ESRGAN x4plus works.");
                int w = size.Width * factor, h = size.Height * factor;
                SavePng(big, w, h, saveTo);
                return (w, h);
            }, ct);
        }
        finally
        {
            try { File.Delete(source); } catch { }
            try { File.Delete(output); } catch { }
            try { File.Delete(saveTo + ".part"); } catch { }
        }
    }

    /// <summary>TalkBuddy's folder for work files (the engine's input and output), made when missing.</summary>
    internal static string WorkFolder()
    {
        var work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Temp");
        Directory.CreateDirectory(work);
        return work;
    }

    /// <summary>
    /// Writes the picture as the engine wants it: an upright PNG (phone photos are often stored sideways) without
    /// see-through parts, shrunk to <paramref name="longestSide"/> when that's given and the picture is bigger.
    /// </summary>
    internal static void WriteUprightPng(string picture, string to, int longestSide = 0)
    {
        using var decoded = ImageGenService.DecodeOriented(picture) ?? throw new InvalidOperationException("That picture couldn't be read.");
        int w = decoded.Width, h = decoded.Height;
        if (longestSide > 0 && Math.Max(w, h) > longestSide)
        {
            double k = (double)longestSide / Math.Max(w, h);
            (w, h) = (Math.Max(1, (int)Math.Round(w * k)), Math.Max(1, (int)Math.Round(h * k)));
        }
        using var opaque = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(opaque))
        {
            canvas.Clear(SKColors.White);   // see-through parts become white, as they look in most viewers
            if (w == decoded.Width && h == decoded.Height) canvas.DrawBitmap(decoded, 0, 0);
            else
            {
                using var image = SKImage.FromBitmap(decoded);
                canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
        }
        using var fs = File.Create(to);
        using var data = opaque.Encode(SKEncodedImageFormat.Png, 100);
        data.SaveTo(fs);
    }

    /// <summary>Saves <paramref name="made"/> at <paramref name="width"/> × <paramref name="height"/> as a PNG, by way of a ".part" file.</summary>
    internal static void SavePng(SKBitmap made, int width, int height, string saveTo)
    {
        SKBitmap? resized = null;
        try
        {
            if (made.Width != width || made.Height != height)
                resized = made.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque),
                                      new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                          ?? throw new InvalidOperationException("The bigger picture couldn't be resized.");
            var part = saveTo + ".part";
            using (var fs = File.Create(part))
            using (var data = (resized ?? made).Encode(SKEncodedImageFormat.Png, 100)) data.SaveTo(fs);
            File.Move(part, saveTo, overwrite: true);
        }
        finally { resized?.Dispose(); }
    }

    // ── The built-in engine ─────────────────────────────────────────────────

    /// <summary>The engine's command-line tool, beside its server. Null when the picture engine isn't installed.</summary>
    public static string? EngineTool()
    {
        var server = PictureEngineHost.FindServer();
        if (server is null) return null;
        var cli = Path.Combine(Path.GetDirectoryName(server)!, OperatingSystem.IsWindows() ? "sd-cli.exe" : "sd-cli");
        return File.Exists(cli) ? cli : null;
    }

    private static readonly Regex Tiles = new(@"(\d+)/(\d+) -", RegexOptions.Compiled);

    private static async Task RunEngineAsync(Job job)
    {
        var cli = EngineTool() ?? throw new InvalidOperationException("The picture engine isn't installed. Get it from the online helper's Picture engine card.");
        var log = await RunUpscaleAsync(cli, job, onProcessor: false);
        if (File.Exists(job.Output) || job.Ct.IsCancellationRequested) return;
        // The card was full (a chat model, a painting): the processor does it instead, slower
        if (LooksOutOfMemory(log))
        {
            job.Progress?.Report(0);
            log = await RunUpscaleAsync(cli, job, onProcessor: true);
            if (File.Exists(job.Output) || job.Ct.IsCancellationRequested) return;
        }
        throw new InvalidOperationException("The upscaler stopped: " + LastError(log));
    }

    private static async Task<string> RunUpscaleAsync(string cli, Job job, bool onProcessor)
    {
        if (onProcessor) job.Note?.Invoke("The graphics card is full, so the processor is doing it: this can take 10 minutes or more (Stop ends it).");
        var args = new List<string> { "-M", "upscale", "--upscale-model", job.Upscaler, "--init-img", job.Picture, "-o", job.Output };
        if (onProcessor) args.AddRange(["--backend", "cpu"]);
        var (text, exitCode) = await RunToolAsync(cli, args, line =>
        {
            var m = Tiles.Match(line);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out var done) || !int.TryParse(m.Groups[2].Value, out var all) || all <= 0) return false;
            job.Progress?.Report(Math.Clamp((double)done / all, 0, 1));
            return true;
        }, job.Ct);
        // sd-cli writes the input back out (and says "saved") when the upscaler fails: only a real result counts.
        // A full card comes first (the caller tries the processor), then a file it can't read.
        bool full = LooksOutOfMemory(text);
        bool unusable = text.Contains("sd_upscaler_create failed", StringComparison.Ordinal)
                        || text.Contains("unsupported image upscaler", StringComparison.Ordinal);
        if (full || unusable || exitCode != 0) { try { File.Delete(job.Output); } catch { } }
        if (unusable && !full)
            throw new InvalidOperationException($"{Path.GetFileName(job.Upscaler)} isn't an upscaler TalkBuddy can use. Real-ESRGAN x4plus works.");
        return text;
    }

    /// <summary>
    /// Runs one job of the engine's command-line tool, inside TalkBuddy's job object (closing TalkBuddy ends it) and
    /// killed by <paramref name="ct"/>. Every output line goes to <paramref name="progress"/> first (both streams, so
    /// it must be thread-safe); the lines it doesn't take (returns false) are the log.
    /// </summary>
    internal static async Task<(string Log, int ExitCode)> RunToolAsync(string cli, IEnumerable<string> args, Func<string, bool> progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(cli)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(cli)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var log = new StringBuilder();
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("The picture engine couldn't start.");
        EngineHost.JobObject.Adopt(proc);   // closing TalkBuddy ends it too
        using var reg = ct.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });

        async Task Read(StreamReader reader)
        {
            // Progress lines end in "\r" (a bar redrawn in place), the rest in "\n"
            var buf = new char[2048];
            var line = new StringBuilder();
            int n;
            while ((n = await reader.ReadAsync(buf)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    char c = buf[i];
                    if (c is not ('\r' or '\n')) { line.Append(c); continue; }
                    if (line.Length == 0) continue;
                    var text = line.ToString();
                    line.Clear();
                    if (!progress(text)) lock (log) log.AppendLine(text);
                }
            }
            if (line.Length > 0) lock (log) log.AppendLine(line.ToString());
        }
        await Task.WhenAll(Read(proc.StandardOutput), Read(proc.StandardError), proc.WaitForExitAsync(CancellationToken.None));
        return (log.ToString(), proc.ExitCode);
    }

    internal static bool LooksOutOfMemory(string log) =>
        log.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
        || log.Contains("cudaMalloc", StringComparison.OrdinalIgnoreCase)
        || log.Contains("failed to allocate", StringComparison.OrdinalIgnoreCase);

    internal static string LastError(string log)
    {
        var errors = log.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("[E]", StringComparison.Ordinal)).ToList();
        if (errors.Count == 0) return "it ended without a picture.";
        var last = errors[^1][3..].Trim();
        var at = last.LastIndexOf(" --- ", StringComparison.Ordinal);   // "... --- upscaler.cpp:97"
        return at > 0 ? last[..at] : last;
    }

    // ── The classic engine ──────────────────────────────────────────────────

    private static Task RunClassicAsync(Job job) => Task.Run(() =>
    {
        ImageGenService.PrepareClassicNative();
        if (!ClassicGpu.PicturesOnCuda)
            job.Note?.Invoke("The processor is doing it, which can take a long time. The picture engine (online helper) is much faster.");
        var image = ImageGenService.LoadHpphImage(job.Picture) ?? throw new InvalidOperationException("That picture couldn't be read.");
        EventHandler<StableDiffusionProgressEventArgs> onTile = (_, a) =>
        {
            if (a.Steps > 0) job.Progress?.Report(Math.Clamp((double)a.Step / a.Steps, 0, 1));
        };
        StableDiffusionCpp.Progress += onTile;
        try
        {
            job.Ct.ThrowIfCancellationRequested();
            using var model = new UpscaleModel(UpscaleModelParameter.Create().WithModelPath(job.Upscaler).WithMultithreading());
            job.Ct.ThrowIfCancellationRequested();   // the classic engine can't stop mid-picture
            var big = model.Upscale(image, ModelScale) ?? throw new InvalidOperationException("The upscaler didn't make a picture.");
            File.WriteAllBytes(job.Output, ImageGenService.ToPng(big));
        }
        finally { StableDiffusionCpp.Progress -= onTile; }
    }, job.Ct);
}

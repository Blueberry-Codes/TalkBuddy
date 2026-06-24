using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using HPPH;
using HPPH.SkiaSharp;
using SkiaSharp;
using StableDiffusion.NET;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

public record ImageGenParams(
    string Prompt,
    string NegativePrompt = "",
    int    Width          = 512,
    int    Height         = 512,
    int    Steps          = 20,
    double CfgScale       = 7.0,
    string SamplerName    = "Euler a",
    int    Seed           = -1,
    bool   UseKarras      = false,
    bool   HiresFix       = false,
    float  HiresScale     = 1.5f,
    float  HiresDenoising = 0.5f
);

public class ImageGenService : IDisposable
{
    private static readonly object _initLock = new();
    private static bool _eventsInitialized;

    private DiffusionModel? _model;
    private string? _loadedModelPath;
    private string? _loadedVaePath;
    private string? _loadedClipLPath;
    private string? _loadedClipGPath;
    private string? _loadedT5xxlPath;
    private string? _loadedLlmPath;
    private string? _loadedControlNetPath;
    private EventHandler<StableDiffusionProgressEventArgs>? _progressHandler;
    private EventHandler<StableDiffusionLogEventArgs>?      _logHandler;

    public event Action<int, int>? ProgressUpdated; // step, totalSteps

    // ── Native log capture ────────────────────────────────────────────────
    // sd.cpp emits its real diagnostics (tensor mismatches, missing encoders,
    // OOM, wrong-architecture errors) through StableDiffusionCpp.Log. We buffer
    // the last N lines so a crash/throw can be explained with the actual native
    // message instead of a generic "model failed to load". Warn/Error lines are
    // also appended to %AppData%\TalkBuddy\imagegen.log for sharing/diagnosis.
    private const int MaxLogLines = 100;
    private readonly object _logLock = new();
    private readonly Queue<string> _recentLog = new();

    /// <summary>Most recent Error-level line from the native library, if any.</summary>
    public string? LastNativeError { get; private set; }

    /// <summary>The last <see cref="MaxLogLines"/> native log lines (all levels), newest last.</summary>
    public string RecentLog
    {
        get { lock (_logLock) return string.Join(Environment.NewLine, _recentLog); }
    }

    /// <summary>Clears the buffered native log and last-error marker (call before a fresh load/generate).</summary>
    public void ResetLog()
    {
        lock (_logLock) _recentLog.Clear();
        LastNativeError     = null;
        LastImageLooksBlank = false;
    }

    private static string LogFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "imagegen.log");

    private void OnNativeLog(string level, string text)
    {
        var msg  = text.TrimEnd('\r', '\n');
        if (msg.Length == 0) return;
        var line = $"[{level}] {msg}";

        lock (_logLock)
        {
            _recentLog.Enqueue(line);
            while (_recentLog.Count > MaxLogLines) _recentLog.Dequeue();
        }

        var isError = level.Equals("Error", StringComparison.OrdinalIgnoreCase);
        if (isError) LastNativeError = msg;

        // Persist Warn/Error only — Debug/Info include per-tensor spam during load.
        if (isError || level.Equals("Warn", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFilePath)!);
                File.AppendAllText(LogFilePath, $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch { /* logging must never throw */ }
        }
    }

    // When true, skips FA/standard tiers and loads directly with CLIP+VAE on CPU + VAE tiling
    public bool LowVramMode { get; set; }

    // External VAE — empty = use VAE baked into the model
    public string VaePath    { get; set; } = "";
    // Text encoders — empty = use encoder baked into the model (works for SD1.x/SDXL)
    // Set for FLUX (ClipL + T5xxl), SD3 (ClipL + ClipG + T5xxl).
    public string ClipLPath  { get; set; } = "";
    public string ClipGPath  { get; set; } = "";
    public string T5xxlPath  { get; set; } = "";
    // LLM text encoder (sd.cpp --llm) — required for Z-Image (Qwen3) and Qwen-Image (Qwen2.5-VL).
    public string LlmPath    { get; set; } = "";

    // LoRA folder + active selections — applied per-generation, no model reload needed
    public string LoraFolder { get; set; } = "";
    public List<LoraSelection> ActiveLoras { get; set; } = [];

    // ControlNet model — loaded at model-load time (requires model reload when changed)
    public string ControlNetModelPath { get; set; } = "";

    // ControlNet control image path — loaded per-generation from disk
    public string ControlNetImagePath { get; set; } = "";

    // Forces the next LoadModelAsync call to reload even if path matches
    public void ForceReloadOnNext()
    {
        _loadedModelPath       = null;
        _loadedVaePath         = null;
        _loadedClipLPath       = null;
        _loadedClipGPath       = null;
        _loadedT5xxlPath       = null;
        _loadedLlmPath         = null;
        _loadedControlNetPath  = null;
    }

    public static readonly IReadOnlyList<string> SamplerNames =
    [
        "Euler a", "Euler", "Heun",
        "DPM2", "DPM++ 2S a", "DPM++ 2M", "DPM++ 2M v2",
        "LCM", "TCD", "DDIM", "ER SDE",
    ];

    public static List<string> ScanModels(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return [];
        // .gguf included: modern diffusion-only models (Flux, Z-Image, Qwen-Image)
        // are frequently distributed as gguf quants. They load via the diffusion-model
        // path with external VAE + text encoder (see ModelInspector / Base()).
        return [.. Directory.GetFiles(folder, "*.safetensors")
            .Concat(Directory.GetFiles(folder, "*.ckpt"))
            .Concat(Directory.GetFiles(folder, "*.gguf"))
            .Select(Path.GetFileName)
            .Where(n => n != null)
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
    }

    // Cached architecture inspection (reading a model header costs a file open + JSON parse).
    private string? _archInspectedPath;
    private ModelArchInfo? _archInfo;

    /// <summary>
    /// Detects what a model file is and what companion files it needs, by reading the
    /// real tensor names. Result is cached per path. Never throws.
    /// </summary>
    public ModelArchInfo InspectModel(string fullPath)
    {
        if (_archInspectedPath == fullPath && _archInfo is not null) return _archInfo;
        _archInfo = ModelInspector.Inspect(fullPath);
        _archInspectedPath = fullPath;
        return _archInfo;
    }

    public ImageGenService()
    {
        lock (_initLock)
        {
            if (!_eventsInitialized)
            {
                StableDiffusionCpp.InitializeEvents();
                _eventsInitialized = true;
            }
        }
        _progressHandler = (_, a) => ProgressUpdated?.Invoke(a.Step, a.Steps);
        StableDiffusionCpp.Progress += _progressHandler;

        _logHandler = (_, a) => OnNativeLog(a.Level.ToString(), a.Text ?? "");
        StableDiffusionCpp.Log += _logHandler;
    }

    public async Task LoadModelAsync(string fullPath, CancellationToken ct = default)
    {
        // Reload if model, VAE, any text encoder, the LLM encoder, or ControlNet model changed
        if (_loadedModelPath == fullPath && _loadedVaePath == VaePath
            && _loadedClipLPath == ClipLPath && _loadedClipGPath == ClipGPath
            && _loadedT5xxlPath == T5xxlPath && _loadedLlmPath == LlmPath
            && _loadedControlNetPath == ControlNetModelPath) return;

        _model?.Dispose();
        _model                = null;
        _loadedModelPath      = null;
        _loadedVaePath        = null;
        _loadedClipLPath      = null;
        _loadedClipGPath      = null;
        _loadedT5xxlPath      = null;
        _loadedLlmPath        = null;
        _loadedControlNetPath = null;

        // Give the native runtime time to release GPU resources from the previous model
        // before we attempt to allocate a new context. Without this, sd.cpp can crash on
        // rapid model switches because CUDA is still tearing down the old context.
        await Task.Run(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });

        // Inspect the file to decide HOW to load it. All-in-one checkpoints (classic
        // SD/SDXL with CLIP+VAE baked in) load via WithModelPath. Modern diffusion-only
        // files (Flux, Z-Image, Qwen-Image, SD3) MUST load via WithDiffusionModelPath
        // with the VAE + text encoder supplied separately — calling WithModelPath on
        // those makes sd.cpp hunt for VAE/encoder tensors that aren't there and abort
        // ("tensor 'first_stage_model...' not in model file").
        var arch = InspectModel(fullPath);

        // Builds the base parameter set, routing the model path by architecture and
        // attaching external VAE, text encoders (CLIP/T5), LLM encoder, and ControlNet.
        DiffusionModelParameter Base() {
            var p = DiffusionModelParameter.Create().WithMultithreading();
            if (arch.IsDiffusionOnly) p = p.WithDiffusionModelPath(fullPath);
            else                      p = p.WithModelPath(fullPath);
            if (!string.IsNullOrEmpty(VaePath))              p = p.WithVae(VaePath);
            if (!string.IsNullOrEmpty(ClipLPath))            p.ClipLPath       = ClipLPath;
            if (!string.IsNullOrEmpty(ClipGPath))            p.ClipGPath       = ClipGPath;
            if (!string.IsNullOrEmpty(T5xxlPath))            p.T5xxlPath       = T5xxlPath;
            if (!string.IsNullOrEmpty(LlmPath))              p = p.WithLLMPath(LlmPath);
            if (!string.IsNullOrEmpty(ControlNetModelPath))  p.ControlNetPath  = ControlNetModelPath;
            return p;
        }

        DiffusionModel? loaded = null;

        if (LowVramMode)
        {
            // Low-VRAM mode: skip high-VRAM tiers, load directly with CPU offloading
            // CLIP on CPU saves ~1 GB; VAE on CPU saves ~1-2 GB; VAE tiling prevents OOM on large images
            var p = Base().WithClipNetOnCpu().WithVaeOnCpu().WithVaeTiling();
            loaded = await Task.Run(() => new DiffusionModel(p), ct);
        }
        else
        {
            // Normal mode: three-tier fallback.
            // Each tier is silently swallowed so the next one runs.
            // If VS debugger is attached it pauses on caught NullReferenceExceptions —
            // just click Continue to let the fallback proceed.

            // Tier 1 — FlashAttention (fastest, may fail on some GPU/driver combos)
            if (!ct.IsCancellationRequested && loaded == null)
                try
                {
                    var p = Base().WithFlashAttention();
                    loaded = await Task.Run(() => new DiffusionModel(p), ct);
                }
                catch when (!ct.IsCancellationRequested) { }

            // Tier 2 — Standard GPU (no FA)
            if (!ct.IsCancellationRequested && loaded == null)
                try
                {
                    var p = Base();
                    loaded = await Task.Run(() => new DiffusionModel(p), ct);
                }
                catch when (!ct.IsCancellationRequested) { }

            // Tier 3 — Low-VRAM fallback (CLIP + VAE on CPU, VAE tiling)
            if (!ct.IsCancellationRequested && loaded == null)
            {
                var p = Base().WithClipNetOnCpu().WithVaeOnCpu().WithVaeTiling();
                loaded = await Task.Run(() => new DiffusionModel(p), ct);
                // If this also throws, let it propagate — caller shows the error
            }
        }

        if (ct.IsCancellationRequested) return;
        _model                = loaded;
        _loadedModelPath      = fullPath;
        _loadedVaePath        = VaePath;
        _loadedClipLPath      = ClipLPath;
        _loadedClipGPath      = ClipGPath;
        _loadedT5xxlPath      = T5xxlPath;
        _loadedLlmPath        = LlmPath;
        _loadedControlNetPath = ControlNetModelPath;
    }

    public bool IsModelLoaded => _model != null;
    public string? LoadedModelPath => _loadedModelPath;

    private static Sampler MapSampler(string name) => name.ToLowerInvariant() switch
    {
        "euler a" or "euler_a"   => Sampler.Euler_A,
        "heun"                   => Sampler.Heun,
        "dpm2"                   => Sampler.DPM2,
        "dpm++ 2s a"             => Sampler.DPMPP2SA,
        "dpm++ 2m"               => Sampler.DPMPP2M,
        "dpm++ 2m v2"            => Sampler.DPMPP2Mv2,
        "lcm"                    => Sampler.LCM,
        "tcd"                    => Sampler.TCD,
        "ddim" or "ddim_trailing"=> Sampler.DDIM_Trailing,
        "er sde" or "er_sde"     => Sampler.ER_SDE,
        _                        => Sampler.Euler,
    };

    public async Task<Bitmap> GenerateAsync(ImageGenParams p, CancellationToken ct)
    {
        if (_model == null)
            throw new InvalidOperationException("No model loaded.");

        var param = ImageGenerationParameter.TextToImage(p.Prompt)
            .WithNegativePrompt(p.NegativePrompt)
            .WithSize(p.Width, p.Height)
            .WithCfg((float)p.CfgScale)
            .WithSampler(MapSampler(p.SamplerName))
            .WithSteps(p.Steps)
            .WithSeed(p.Seed);

        if (p.UseKarras)
            param = param.WithScheduler(Scheduler.Karras);

        if (p.HiresFix)
        {
            param.Hires.DenoisingStrength = p.HiresDenoising;
            param.Hires.Upscaler          = HiresUpscaler.Latent;
            param.Hires.Scale             = p.HiresScale;
        }

        // Attach active LoRAs (applied at runtime, no model reload required)
        foreach (var ls in ActiveLoras)
        {
            if (string.IsNullOrEmpty(ls.FileName)) continue;
            var loraPath = string.IsNullOrEmpty(LoraFolder)
                ? ls.FileName
                : Path.Combine(LoraFolder, ls.FileName);
            if (File.Exists(loraPath))
                param.Loras.Add(new Lora(loraPath) { Multiplier = ls.Multiplier });
        }

        // Attach ControlNet control image (optional — requires CN model to be loaded)
        if (!string.IsNullOrEmpty(ControlNetModelPath) && !string.IsNullOrEmpty(ControlNetImagePath)
            && File.Exists(ControlNetImagePath))
        {
            var cnImage = LoadHpphImage(ControlNetImagePath);
            if (cnImage != null)
                param = param.WithControlNet(cnImage);
        }

        var image = await Task.Run(() => _model.GenerateImage(param), ct);

        if (image == null)
            throw new InvalidOperationException("Generation returned null.");

        var pngBytes = image.ToPng();
        LastImageLooksBlank = LooksBlank(pngBytes);
        return new Bitmap(new MemoryStream(pngBytes));
    }

    /// <summary>
    /// True if the most recent generation decoded to a flat/uniform image (all white,
    /// all black, or a single colour). That's the signature of a VAE mismatch or an
    /// fp8 precision overflow (NaN latents) — the diffusion ran but the decode is junk.
    /// </summary>
    public bool LastImageLooksBlank { get; private set; }

    private static bool LooksBlank(byte[] pngBytes)
    {
        try
        {
            using var bmp = SKBitmap.Decode(pngBytes);
            if (bmp == null || bmp.Width < 2 || bmp.Height < 2) return false;
            int w = bmp.Width, h = bmp.Height, min = 255, max = 0;
            // Sample a 16×16 grid of luma; a real image has variance, a blank/NaN decode doesn't.
            for (int gy = 0; gy < 16; gy++)
            for (int gx = 0; gx < 16; gx++)
            {
                var px   = bmp.GetPixel(gx * (w - 1) / 15, gy * (h - 1) / 15);
                int luma = (px.Red * 30 + px.Green * 59 + px.Blue * 11) / 100;
                if (luma < min) min = luma;
                if (luma > max) max = luma;
            }
            return (max - min) < 4;
        }
        catch { return false; }
    }

    /// <summary>
    /// Translates the most recent native sd.cpp errors (captured in <see cref="RecentLog"/>)
    /// into a plain-English explanation of what's actually wrong and what file the model
    /// needs. Returns null if nothing recognisable is in the log. Ground-truth based — it
    /// reports what the engine complained about, not a guess from the filename.
    /// </summary>
    public string? DiagnoseLastFailure()
    {
        var log = RecentLog;
        if (string.IsNullOrEmpty(log)) return null;
        bool Has(string s) => log.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (Has("get sd version from file failed"))
            return "The image engine doesn't recognise this model's architecture — it may be unsupported (e.g. Ideogram) or a corrupt file.";

        if (Has("x_embedder") && Has("wrong shape"))
            return "This file's tensor layout isn't supported by the image engine (common with some GGUF quants). Try the .safetensors version of this model instead.";

        if (Has("time_conv") || (Has("first_stage_model") && Has("upsamples")))
            return "VAE type mismatch: this model needs a Wan / temporal-style VAE — a standard Flux/SD VAE (like ae.safetensors) won't load. Check the model's page for its exact VAE.";

        if (Has("text_encoders.llm") && (Has("q_norm") || Has("k_norm")))
            return "Text-encoder mismatch: this model expects a Qwen3 encoder (with QK-norm). Make sure the LLM slot is a real Qwen3 — some quant layouts aren't recognised, so try a different Qwen3 build (e.g. the safetensors encoder).";

        if (Has("text_encoders.llm") && Has("embed_tokens"))
            return "No compatible LLM text encoder loaded — set the LLM slot to this model's Qwen3 encoder.";

        if (Has("first_stage_model") && Has("not in model file"))
            return "VAE missing or wrong: set the VAE slot to the VAE this model needs.";

        if (Has("load tensors from model loader failed"))
            return "The model failed to load — open %AppData%\\TalkBuddy\\imagegen.log to see the exact tensors involved.";

        return null;
    }

    // Loads an image file into HPPH.Image<ColorRGB> via SkiaSharp for use as a ControlNet control image
    private static Image<ColorRGB>? LoadHpphImage(string path)
    {
        try
        {
            using var skBmp = SKBitmap.Decode(path);
            if (skBmp == null) return null;
            var px = new ColorRGB[skBmp.Width * skBmp.Height];
            var skPx = skBmp.Pixels; // SKColor[]
            for (int i = 0; i < px.Length; i++)
                px[i] = new ColorRGB(skPx[i].Red, skPx[i].Green, skPx[i].Blue);
            return Image<ColorRGB>.Create(px.AsSpan(), skBmp.Width, skBmp.Height);
        }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_progressHandler != null)
        {
            StableDiffusionCpp.Progress -= _progressHandler;
            _progressHandler = null;
        }
        if (_logHandler != null)
        {
            StableDiffusionCpp.Log -= _logHandler;
            _logHandler = null;
        }
        _model?.Dispose();
        _model = null;
        GC.SuppressFinalize(this);
    }
}

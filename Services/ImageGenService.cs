using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using HPPH;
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
    float  HiresDenoising = 0.5f,
    // Photo editing (image-to-image). When InitImagePath is set, the photo is resized to
    // Width x Height and redrawn; Strength is how far the result may move away from it
    // (0 keeps the photo, 1 ignores it).
    string? InitImagePath = null,
    float  Strength       = 0.55f,
    // Inpainting ("Paint an Area"): a painted mask PNG (white = repaint). Requires InitImagePath.
    // The result is blended back into the original photo at its full resolution.
    byte[]? MaskPng       = null,
    bool   FillMasked     = false,  // fill the painted area from its surroundings first (for removals)
    // Instruction editing ("Describe a Change"): InitImagePath is passed as a *reference* image
    // that edit models (Qwen-Image-Edit, FLUX Kontext) change according to the prompt.
    bool   UseAsReference = false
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
    private string? _loadedTokenizerPath;
    private string? _loadedExtras;           // the engine's other found files and settings (EngineExtras), joined
    private ImageRecipe? _engineRecipe;      // the loaded model's family recipe: its schedule, scheduler and size step
    private EventHandler<StableDiffusionProgressEventArgs>? _progressHandler;
    private EventHandler<StableDiffusionLogEventArgs>?      _logHandler;

    public event Action<int, int>? ProgressUpdated; // step, totalSteps

    // ── Built-in picture engine (stable-diffusion.cpp's sd-server, run as its own program) ──
    private PictureEngineHost? _engine;

    /// <summary>
    /// True = load and paint with the built-in picture engine instead of the in-app (classic) one.
    /// Set it before loading; changing it forces the next load. A failure in the engine never takes
    /// TalkBuddy down, so no crash flag is needed on this path.
    /// </summary>
    public bool UseEngine
    {
        get => _useEngine;
        set
        {
            if (_useEngine == value) return;
            _useEngine = value;
            ForceReloadOnNext();
            if (!value) { _engine?.Dispose(); _engine = null; }
            else { _model?.Dispose(); _model = null; }
        }
    }
    private bool _useEngine;
    private static bool _classicWarm;   // the classic engine's first CUDA picture compiles kernels for the card

    /// <summary>Plain-English stage while the engine works ("Loading the model…", "Painting…").</summary>
    public event Action<string>? StageChanged;

    /// <summary>Live preview PNGs while the engine paints (only requested when someone listens).</summary>
    public event Action<byte[]>? PreviewReady;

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

        // Persist Warn/Error only: Debug/Info include per-tensor spam during load.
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

    // External VAE: empty = use VAE baked into the model
    public string VaePath    { get; set; } = "";
    // Text encoders: empty = use encoder baked into the model (works for SD1.x/SDXL)
    // Set for FLUX (ClipL + T5xxl), SD3 (ClipL + ClipG + T5xxl).
    public string ClipLPath  { get; set; } = "";
    public string ClipGPath  { get; set; } = "";
    public string T5xxlPath  { get; set; } = "";
    // LLM text encoder (sd.cpp --llm): required for Z-Image (Qwen3) and Qwen-Image (Qwen2.5-VL).
    public string LlmPath    { get; set; } = "";

    /// <summary>The text encoders folder, where a word list (tokenizer.json) is looked for when the text encoder's own folder has none.</summary>
    public string TextEncodersFolder { get; set; } = "";

    /// <summary>
    /// What the engine needs beside the chosen files, found by TalkBuddy: the P-H3 text connector when the H3 models
    /// read through Qwen3-VL 4B, Ideogram 4's unconditional half, and a GGUF text encoder's vision add-on (Qwen-Image 2.1
    /// and the H3 models need it to edit from a picture). Plus the family's sampler settings for the engine's start.
    /// </summary>
    public (string Connector, string Uncond, string Vision, string SampleArgs) EngineExtras(string modelPath)
    {
        var info = InspectModel(modelPath);
        string connector = "", uncond = "", vision = "";
        if (info.Arch is ModelArch.MiniMaxH3Image or ModelArch.PH3Image && !string.IsNullOrEmpty(LlmPath)
            && PartDetective.Identify(LlmPath) is { Text: TextFamily.Qwen3Vl, Width: 2560, HasConnector: false })
            connector = PartDetective.ConnectorFor(LlmPath) ?? "";
        if (info.Arch == ModelArch.Ideogram4)
            uncond = PartDetective.IdeogramUncondFor(modelPath) ?? "";
        if (info.Arch is ModelArch.QwenImage21 or ModelArch.Fibo2 or ModelArch.MiniMaxH3Image or ModelArch.PH3Image
            && LlmPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            vision = VisionFiles.FindFor(LlmPath) ?? "";
        var args = ImageRecipes.For(info, Path.GetFileName(modelPath))?.ExtraSampleArgs ?? "";
        return (connector, uncond, vision, args);
    }

    /// <summary>
    /// The word list the model's text encoder needs handed over separately (MOSS-Image's Qwen3.5), found beside
    /// the chosen text encoder or in the text encoders folder; "" when the model needs none or there is none yet.
    /// Only the built-in engine reads it.
    /// </summary>
    public string TokenizerPathFor(string modelPath)
    {
        var info = InspectModel(modelPath);
        if (!info.NeedsTokenizer) return "";
        var llmFolder = string.IsNullOrEmpty(LlmPath) ? "" : Path.GetDirectoryName(LlmPath);
        return TokenizerFiles.FindFor(info.NeedLlm, llmFolder, TextEncodersFolder);
    }

    // LoRA folder + active selections: applied per-generation, no model reload needed
    public string LoraFolder { get; set; } = "";
    public List<LoraSelection> ActiveLoras { get; set; } = [];

    // ControlNet model: loaded at model-load time (requires model reload when changed)
    public string ControlNetModelPath { get; set; } = "";

    // ControlNet control image path: loaded per-generation from disk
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
        _loadedTokenizerPath   = null;
        _loadedExtras          = null;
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
        try
        {
            return [.. Directory.GetFiles(folder, "*.safetensors")
                .Concat(Directory.GetFiles(folder, "*.ckpt"))
                .Concat(Directory.GetFiles(folder, "*.gguf"))
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }   // an unplugged drive
    }

    // Cached architecture inspection (reading a model header costs a file open + JSON parse).
    private string? _archInspectedPath;
    private ModelArchInfo? _archInfo;

    /// <summary>
    /// Detects what a model file is and what companion files it needs, by reading the
    /// real tensor names. Result is cached per path. Never throws.
    /// </summary>
    private (long, DateTime) _archInspectedStamp;

    public ModelArchInfo InspectModel(string fullPath)
    {
        var stamp = Stamp(fullPath);
        if (_archInspectedPath == fullPath && _archInspectedStamp == stamp && _archInfo is not null) return _archInfo;
        _archInfo = ModelInspector.Inspect(fullPath);
        _archInspectedPath = fullPath;
        _archInspectedStamp = stamp;
        return _archInfo;

        static (long, DateTime) Stamp(string path)
        {
            try { var info = new FileInfo(path); return info.Exists ? (info.Length, info.LastWriteTimeUtc) : (-1, default); }
            catch { return (-1, default); }
        }
    }

    public ImageGenService() { }

    /// <summary>Sets up the classic engine's native side once (also used by the upscaler, which needs no picture model).</summary>
    internal static void PrepareClassicNative()
    {
        lock (_initLock)
        {
            if (_eventsInitialized) return;
            ClassicGpu.ConfigurePictures();   // use the NVIDIA card without a CUDA toolkit installed
            StableDiffusionCpp.InitializeEvents();
            _eventsInitialized = true;
        }
    }

    private void EnsureNativeEvents()
    {
        lock (_initLock)
        {
            if (_progressHandler is not null) return;
            PrepareClassicNative();   // same lock: Monitor locks are re-entrant
            _progressHandler = (_, a) => ProgressUpdated?.Invoke(a.Step, a.Steps);
            StableDiffusionCpp.Progress += _progressHandler;

            _logHandler = (_, a) => OnNativeLog(a.Level.ToString(), a.Text ?? "");
            StableDiffusionCpp.Log += _logHandler;
        }
    }

    // ── Crash note ────────────────────────────────────────────────────────
    // stable-diffusion.cpp aborts the whole process on some failures (e.g. a model that doesn't
    // fit in GPU memory), which .NET can't catch. A flag file written around native work lets the
    // next Image Studio session explain what happened instead of the app just vanishing.

    /// <summary>Settable so isolated checks never touch the real AppData flag.</summary>
    public static string CrashFlagPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "imagegen_in_progress.flag");

    private static void WriteCrashFlag(string stage, string? modelPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashFlagPath)!);
            File.WriteAllText(CrashFlagPath, $"{stage}|{modelPath}");
        }
        catch { }
    }

    private static void DeleteCrashFlag() { try { File.Delete(CrashFlagPath); } catch { } }

    /// <summary>If the last session died during native image work, returns a plain-English note (once).</summary>
    public static string? TakeCrashNote()
    {
        try
        {
            if (!File.Exists(CrashFlagPath)) return null;
            var parts = File.ReadAllText(CrashFlagPath).Split('|', 2);
            DeleteCrashFlag();
            var model = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? Path.GetFileName(parts[1]) : "the image model";
            var doing = parts[0] == "generating" ? "making an image with" : "loading";
            return $"TalkBuddy closed unexpectedly last time while {doing} {model}. The usual causes are a model "
                 + "that needs more GPU memory than this computer has (turn on Low VRAM, or pick a smaller model), "
                 + "or the wrong text encoder / VAE for that model (check the hint under the encoder boxes).";
        }
        catch { return null; }
    }

    /// <summary>True when the last load keeps model weights in system RAM (Low VRAM, or a model bigger than the GPU).</summary>
    public bool WeightsOffloaded { get; private set; }

    /// <summary>
    /// Rough fit test: the files that go to the GPU vs. the largest GPU's memory. Unknown GPU
    /// memory means "don't change behaviour". Leaves ~15% for activations and the CUDA context.
    /// </summary>
    private bool ExceedsVram(string modelPath)
    {
        try
        {
            // The image engine runs on CUDA, so only NVIDIA cards count; subtract what the chat model holds.
            long vram = GpuInfo.DiscreteGpus.Where(g => g.Vendor == GpuVendor.Nvidia).Select(g => g.VramBytes).DefaultIfEmpty(0).Max() - OtherGpuUsageBytes;
            if (vram <= 0) return false;
            static long Size(string? path) => !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0;
            long total = Size(modelPath) + Size(LlmPath) + Size(T5xxlPath);
            return total > vram * 0.85;
        }
        catch { return false; }
    }

    public async Task LoadModelAsync(string fullPath, CancellationToken ct = default)
    {
        if (UseEngine) { await LoadWithEngineAsync(fullPath, ct); return; }
        await Task.Run(EnsureNativeEvents, ct);
        WriteCrashFlag("loading", fullPath);
        try { await LoadModelCoreAsync(fullPath, ct); }
        finally { DeleteCrashFlag(); }
    }

    private async Task LoadModelCoreAsync(string fullPath, CancellationToken ct)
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
        // with the VAE + text encoder supplied separately: calling WithModelPath on
        // those makes sd.cpp hunt for VAE/encoder tensors that aren't there and abort
        // ("tensor 'first_stage_model...' not in model file").
        var arch = InspectModel(fullPath);

        // Split the model between GPU and system RAM when asked (Low VRAM) or when it simply
        // can't fit: without this, sd.cpp tries to put it all in VRAM and aborts the process.
        var offload = LowVramMode || await Task.Run(() => ExceedsVram(fullPath), ct);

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
            if (offload)                                     p.OffloadParamsToCPU = true;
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
            // If VS debugger is attached it pauses on caught NullReferenceExceptions,
            // just click Continue to let the fallback proceed.

            // Tier 1: FlashAttention (fastest, may fail on some GPU/driver combos)
            if (!ct.IsCancellationRequested && loaded == null)
                try
                {
                    var p = Base().WithFlashAttention();
                    loaded = await Task.Run(() => new DiffusionModel(p), ct);
                }
                catch when (!ct.IsCancellationRequested) { }

            // Tier 2: Standard GPU (no FA)
            if (!ct.IsCancellationRequested && loaded == null)
                try
                {
                    var p = Base();
                    loaded = await Task.Run(() => new DiffusionModel(p), ct);
                }
                catch when (!ct.IsCancellationRequested) { }

            // Tier 3: Low-VRAM fallback (CLIP + VAE on CPU, VAE tiling)
            if (!ct.IsCancellationRequested && loaded == null)
            {
                var p = Base().WithClipNetOnCpu().WithVaeOnCpu().WithVaeTiling();
                loaded = await Task.Run(() => new DiffusionModel(p), ct);
                // If this also throws, let it propagate: caller shows the error
            }
        }

        if (ct.IsCancellationRequested) { loaded?.Dispose(); return; }   // don't strand GBs of native memory
        WeightsOffloaded      = offload;
        _model                = loaded;
        _loadedModelPath      = fullPath;
        _loadedVaePath        = VaePath;
        _loadedClipLPath      = ClipLPath;
        _loadedClipGPath      = ClipGPath;
        _loadedT5xxlPath      = T5xxlPath;
        _loadedLlmPath        = LlmPath;
        _loadedControlNetPath = ControlNetModelPath;
    }

    public bool IsModelLoaded => UseEngine ? _engine?.IsRunning == true && _loadedModelPath != null : _model != null;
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
        if (UseEngine) return await GenerateCoreAsync(p, ct);
        WriteCrashFlag("generating", _loadedModelPath);
        try { return await GenerateCoreAsync(p, ct); }
        finally { DeleteCrashFlag(); }
    }

    private async Task<Bitmap> GenerateCoreAsync(ImageGenParams p, CancellationToken ct)
    {
        if (!IsModelLoaded)
            throw new InvalidOperationException("No model loaded.");
        // Qwen-Image 2.1 and the H3 models take sizes in steps of 32
        if (UseEngine && _engineRecipe is { SizeMultiple: > 8 } fit)
            p = p with { Width = ImageRecipes.Fit(p.Width, fit.SizeMultiple), Height = ImageRecipes.Fit(p.Height, fit.SizeMultiple) };

        Image<ColorRGB>? initImg = null, maskImg = null, refImg = null;
        SKBitmap? inpaintOriginal = null, inpaintMask = null;   // kept for the full-res composite
        SKRectI inpaintRegion = default;                         // part of the original that was edited
        int outW = p.Width, outH = p.Height;                     // generation size (inpainting picks its own)
        try
        {
            if (!string.IsNullOrEmpty(p.InitImagePath) && p.MaskPng is { Length: > 0 } maskPng)
            {
                var initPath = p.InitImagePath;
                int longSide = Math.Max(p.Width, p.Height);
                int sizeStep = UseEngine && _engineRecipe is { SizeMultiple: > 16 } step ? step.SizeMultiple : 16;
                var (init, mask, original, maskBmp, region, genW, genH) = await Task.Run(() =>
                {
                    var original = DecodeOriented(initPath)
                        ?? throw new InvalidOperationException("Couldn't open the photo to edit. It may be damaged or in an unsupported format.");
                    SKBitmap? maskBmp = null;
                    try
                    {
                        // Work on just the painted area (plus surrounding context) at full detail,
                        // instead of shrinking the whole photo: small edits come out much sharper.
                        using var fullMask = PhotoMask.LoadBinaryMask(maskPng, original.Width, original.Height);
                        var region = PhotoMask.ContextRegion(fullMask)
                            ?? throw new InvalidOperationException("Paint over the part of the photo you want to change first.");
                        var (genW, genH) = FitEditSize(region.Width, region.Height, longSide, sizeStep);

                        using var crop = new SKBitmap();
                        if (!original.ExtractSubset(crop, region))
                            throw new InvalidOperationException("Couldn't prepare the painted area for editing.");
                        using var sized = crop.Resize(new SKImageInfo(genW, genH), new SKSamplingOptions(SKCubicResampler.Mitchell))
                            ?? throw new InvalidOperationException("Couldn't resize the photo for editing. Try a smaller edit size or a PNG/JPG copy of it.");
                        maskBmp = PhotoMask.CropMask(fullMask, region, genW, genH);
                        using var start = p.FillMasked ? PhotoMask.Prefill(sized, maskBmp) : sized.Copy();
                        return (FromSkia(start), FromSkia(maskBmp), original, maskBmp, region, genW, genH);
                    }
                    catch { maskBmp?.Dispose(); original.Dispose(); throw; }
                }, ct);
                inpaintOriginal = original;
                inpaintMask     = maskBmp;
                inpaintRegion   = region;
                outW = genW; outH = genH;
                initImg = init;
                maskImg = mask;
            }
            else if (!string.IsNullOrEmpty(p.InitImagePath) && p.UseAsReference)
            {
                var reference = await Task.Run(() => LoadHpphImage(p.InitImagePath, p.Width, p.Height), ct)
                    ?? throw new InvalidOperationException("Couldn't open the photo to edit. It may be damaged or in an unsupported format.");
                refImg = reference;   // already resized to the output size
            }
            else if (!string.IsNullOrEmpty(p.InitImagePath))
            {
                // Decode + resize off the UI thread; large screenshots take a moment.
                var init = await Task.Run(() => LoadHpphImage(p.InitImagePath, p.Width, p.Height), ct)
                    ?? throw new InvalidOperationException("Couldn't open the photo to edit. It may be damaged or in an unsupported format.");
                initImg = init;
            }

            byte[] pngBytes;
            if (UseEngine)
            {
                pngBytes = await GenerateWithEngineAsync(p, outW, outH, initImg, maskImg, refImg, ct);
            }
            else
            {
            var param = initImg is not null
                ? ImageGenerationParameter.ImageToImage(p.Prompt, initImg).WithStrength(Math.Clamp(p.Strength, 0.05f, 1f))
                : ImageGenerationParameter.TextToImage(p.Prompt);
            if (maskImg is not null) param = param.WithMaskImage(maskImg);
            if (refImg is not null)  param = param.WithRefImages([refImg]).WithRefImageAutoResize(false);

            param = param
                .WithNegativePrompt(p.NegativePrompt)
                .WithSize(outW, outH)
                .WithCfg((float)p.CfgScale)
                .WithSampler(MapSampler(p.SamplerName))
                .WithSteps(p.Steps)
                .WithSeed(p.Seed);

            if (p.UseKarras)
                param = param.WithScheduler(Scheduler.Karras);

            if (p.HiresFix)
            {
                param.Hires.Enabled           = true;   // without this SD.NET silently skips the hires pass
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

            // Attach ControlNet control image (optional: requires CN model to be loaded)
            if (!string.IsNullOrEmpty(ControlNetModelPath) && !string.IsNullOrEmpty(ControlNetImagePath)
                && File.Exists(ControlNetImagePath))
            {
                var cnImage = LoadHpphImage(ControlNetImagePath);
                if (cnImage != null)
                    param = param.WithControlNet(cnImage);
            }

            var model = _model!;
            if (ClassicGpu.PicturesOnCuda && !_classicWarm)
                StageChanged?.Invoke("The first picture on this graphics card can take a minute while the driver prepares it. After that it's quick.");
            var image = await Task.Run(() => model.GenerateImage(param), ct);
            _classicWarm = true;

            if (image == null)
                throw new InvalidOperationException("Generation returned null.");

            pngBytes = ToPng(image);
            }
            LastImageLooksBlank = LooksBlank(pngBytes);

            if (inpaintOriginal is { } orig && inpaintMask is { } maskSmall && !LastImageLooksBlank)
            {
                // Paint an Area: blend only the painted region back into the full-size original.
                var generatedPng = pngBytes;
                pngBytes = await Task.Run(() =>
                {
                    using var generated = SKBitmap.Decode(generatedPng)
                        ?? throw new InvalidOperationException("The edited image couldn't be read back for blending.");
                    using var merged = PhotoMask.Composite(orig, generated, maskSmall, inpaintRegion);
                    using var data = merged.Encode(SKEncodedImageFormat.Png, 100);
                    return data.ToArray();
                });
            }
            return new Bitmap(new MemoryStream(pngBytes));
        }
        finally
        {
            inpaintOriginal?.Dispose();
            inpaintMask?.Dispose();
        }
    }

    /// <summary>
    /// True if the most recent generation decoded to a flat/uniform image (all white,
    /// all black, or a single colour). That's the signature of a VAE mismatch or an
    /// fp8 precision overflow (NaN latents): the diffusion ran but the decode is junk.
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
    /// needs. Returns null if nothing recognisable is in the log. Ground-truth based: it
    /// reports what the engine complained about, not a guess from the filename.
    /// </summary>
    public string? DiagnoseLastFailure()
    {
        var log = RecentLog;
        if (string.IsNullOrEmpty(log)) return null;
        bool Has(string s) => log.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (Has("get sd version from file failed"))
            return "The image engine doesn't recognise this model's architecture. It may be unsupported (for example Ideogram) or a damaged file.";

        if (Has("x_embedder") && Has("wrong shape"))
            return "This file's tensor layout isn't supported by the image engine (common with some GGUF quants). Try the .safetensors version of this model instead.";

        if (Has("time_conv") || (Has("first_stage_model") && Has("upsamples")))
            return "VAE type mismatch: this model needs a Wan / temporal-style VAE; a standard Flux/SD VAE (like ae.safetensors) won't load. Check the model's page for its exact VAE.";

        if (Has("text_encoders.llm") && (Has("q_norm") || Has("k_norm")))
            return "Text-encoder mismatch: this model expects a Qwen3 encoder (with QK-norm). Make sure the LLM slot is a real Qwen3. Some quant layouts aren't recognised, so try a different Qwen3 build (e.g. the safetensors encoder).";

        if (Has("text_encoders.llm") && Has("embed_tokens"))
            return "No compatible LLM text encoder loaded. Set the LLM slot to this model's Qwen3 encoder.";

        if (Has("first_stage_model") && Has("not in model file"))
            return "VAE missing or wrong: set the VAE slot to the VAE this model needs.";

        if (Has("load tensors from model loader failed"))
            return "The model failed to load. Open %AppData%\\TalkBuddy\\imagegen.log to see the exact tensors involved.";

        return null;
    }

    // Loads an image file into HPPH.Image<ColorRGB> via SkiaSharp (ControlNet control images and
    // photo-edit sources). When width/height are given the image is resized to exactly that size,
    // because the engine expects the source photo to match the output dimensions.
    internal static Image<ColorRGB>? LoadHpphImage(string path, int? width = null, int? height = null)
    {
        try
        {
            using var decoded = DecodeOriented(path);
            if (decoded == null) return null;
            SKBitmap? resized = null;
            if (width is int w && height is int h && w > 0 && h > 0 && (w != decoded.Width || h != decoded.Height))
                resized = decoded.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            try { return FromSkia(resized ?? decoded); }
            finally { resized?.Dispose(); }
        }
        catch { return null; }
    }

    /// <summary>Encodes the engine's RGB image as a PNG (our own copy loop: HPPH.SkiaSharp was built for SkiaSharp 2).</summary>
    internal static byte[] ToPng(Image<ColorRGB> image)
    {
        int w = image.Width, h = image.Height;
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var buf = new byte[w * h * 4];
        int i = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = image[x, y];
                buf[i++] = c.R; buf[i++] = c.G; buf[i++] = c.B; buf[i++] = 255;
            }
        System.Runtime.InteropServices.Marshal.Copy(buf, 0, bmp.GetPixels(), buf.Length);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Copies a SkiaSharp bitmap (any colour type, incl. Gray8 masks) into an HPPH RGB image for the engine.</summary>
    internal static Image<ColorRGB> FromSkia(SKBitmap skBmp)
    {
        var px = new ColorRGB[skBmp.Width * skBmp.Height];
        var skPx = skBmp.Pixels; // SKColor[]
        for (int i = 0; i < px.Length; i++)
            px[i] = new ColorRGB(skPx[i].Red, skPx[i].Green, skPx[i].Blue);
        return Image<ColorRGB>.Create(px.AsSpan(), skBmp.Width, skBmp.Height);
    }

    /// <summary>Reads just an image's pixel size from its header (no full decode). Null if unreadable.</summary>
    public static (int Width, int Height)? ReadImageSize(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec == null) return null;
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0) return null;
            // Phone photos are often stored sideways with an EXIF rotation; report the upright size.
            return IsQuarterTurn(codec.EncodedOrigin) ? (info.Height, info.Width) : (info.Width, info.Height);
        }
        catch { return null; }
    }

    private static bool IsQuarterTurn(SKEncodedOrigin o) =>
        o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>Decodes an image upright, applying its EXIF orientation (phone photos). Null if unreadable.</summary>
    public static SKBitmap? DecodeOriented(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec == null) return null;
        var raw = SKBitmap.Decode(codec);
        if (raw == null) return null;
        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft) return raw;

        int w = raw.Width, h = raw.Height;
        bool quarter = IsQuarterTurn(origin);
        var upright = new SKBitmap(new SKImageInfo(quarter ? h : w, quarter ? w : h, raw.ColorType, raw.AlphaType));
        using (var c = new SKCanvas(upright))
        {
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:    c.Scale(-1, 1, w / 2f, 0); break;
                case SKEncodedOrigin.BottomRight: c.RotateDegrees(180, w / 2f, h / 2f); break;
                case SKEncodedOrigin.BottomLeft:  c.Scale(1, -1, 0, h / 2f); break;
                case SKEncodedOrigin.LeftTop:     c.Translate(h, 0); c.RotateDegrees(90); c.Scale(1, -1); c.Translate(0, -h); break;
                case SKEncodedOrigin.RightTop:    c.Translate(h, 0); c.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: c.Translate(0, w); c.RotateDegrees(-90); c.Scale(1, -1); c.Translate(0, -h); break;
                case SKEncodedOrigin.LeftBottom:  c.Translate(0, w); c.RotateDegrees(-90); break;
            }
            c.DrawBitmap(raw, 0, 0);
        }
        raw.Dispose();
        return upright;
    }

    /// <summary>
    /// Picks an output size for editing a photo of <paramref name="srcW"/> x <paramref name="srcH"/>:
    /// the longer side becomes <paramref name="longSide"/>, the shorter keeps the photo's shape, and
    /// both are rounded to multiples of 16 (every supported model family accepts that). Very wide or
    /// tall photos are scaled up so the short side is at least 256 (models need that), still keeping
    /// the shape, up to a 2048 long side.
    /// </summary>
    /// <param name="multiple">The size step: 16, or the family's own when it is larger (32 for Qwen-Image 2.1 and the H3 models).</param>
    public static (int Width, int Height) FitEditSize(int srcW, int srcH, int longSide, int multiple = 16)
    {
        longSide = Math.Clamp(longSide, 256, 2048);
        if (srcW <= 0 || srcH <= 0) return (longSide, longSide);
        double longSrc = Math.Max(srcW, srcH), shortSrc = Math.Min(srcW, srcH);
        double scale = longSide / longSrc;
        if (shortSrc * scale < 256) scale = Math.Min(256 / shortSrc, 2048 / longSrc);
        multiple = Math.Max(16, multiple);
        int Round(double v) => Math.Max(multiple, (int)Math.Round(v / multiple) * multiple);
        return (Round(srcW * scale), Round(srcH * scale));
    }

    // ── Built-in picture engine ─────────────────────────────────────────────

    private async Task LoadWithEngineAsync(string fullPath, CancellationToken ct)
    {
        var arch = InspectModel(fullPath);
        // The engine always keeps weights in RAM and copies them to the card, at full speed when they fit;
        // it's only slower (and only worth saying so) when the model really doesn't fit.
        var offload = await Task.Run(() => ExceedsVram(fullPath), ct);
        var tokenizer = TokenizerPathFor(fullPath);
        var extras = EngineExtras(fullPath);
        var files = new PictureModelFiles(fullPath, arch.IsDiffusionOnly, VaePath, ClipLPath, ClipGPath, T5xxlPath,
            LlmPath, ControlNetModelPath, LoraFolder, offload, LowVramMode, Tokenizer: tokenizer,
            EmbeddingsConnectors: extras.Connector, Prediction: arch.VPrediction ? "v" : "",
            UncondModel: extras.Uncond, LlmVision: extras.Vision, ExtraSampleArgs: extras.SampleArgs);
        _engine ??= new PictureEngineHost();
        _engine.IdleReleaseSeconds = EngineIdleReleaseSeconds;
        await _engine.StartAsync(files, ct);
        WeightsOffloaded      = offload;
        _loadedModelPath      = fullPath;
        _loadedVaePath        = VaePath;
        _loadedClipLPath      = ClipLPath;
        _loadedClipGPath      = ClipGPath;
        _loadedT5xxlPath      = T5xxlPath;
        _loadedLlmPath        = LlmPath;
        _loadedControlNetPath = ControlNetModelPath;
        _loadedTokenizerPath  = tokenizer;
        _loadedExtras         = extras.ToString();
        _engineRecipe         = ImageRecipes.For(arch, Path.GetFileName(fullPath));
    }

    /// <summary>
    /// Points the service at the picture model's helper files and options as the Lightbox saved them
    /// (for painting outside the Lightbox, e.g. /picture in the chat). ControlNet isn't used here.
    /// </summary>
    public void ConfigureFromSettings(AppSettings s)
    {
        static string In(string folder, string name) =>
            string.IsNullOrEmpty(name) || string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, name);
        UseEngine           = PictureEngineHost.ShouldUse(s);
        LowVramMode         = s.ImageGenLowVram;
        VaePath             = In(s.VaeModelsFolder, s.LastVaeName);
        ClipLPath           = In(s.TextEncodersFolder, s.LastClipLName);
        ClipGPath           = In(s.TextEncodersFolder, s.LastClipGName);
        T5xxlPath           = In(s.TextEncodersFolder, s.LastT5xxlName);
        LlmPath             = In(s.TextEncodersFolder, s.LastLlmEncoderName);
        TextEncodersFolder  = s.TextEncodersFolder;
        LoraFolder          = s.LoraModelsFolder;
        ActiveLoras         = s.ActiveLoras;
        ControlNetModelPath = "";
        ControlNetImagePath = "";
    }

    /// <summary>
    /// Like <see cref="ConfigureFromSettings(AppSettings)"/>, but only hands over the helper files this model's
    /// family uses, so a leftover encoder in another slot (say a Qwen3 file in the T5 slot) never reaches the engine.
    /// </summary>
    public void ConfigureFromSettings(AppSettings s, string modelPath)
    {
        ConfigureFromSettings(s);
        var info = InspectModel(modelPath);
        if (info.Arch is ModelArch.Unknown or ModelArch.UnknownDiffusionOnly) return;   // not sure: keep the person's choices
        if (!info.NeedsClipL) ClipLPath = "";
        if (!info.NeedsClipG) ClipGPath = "";
        if (!info.NeedsT5)    T5xxlPath = "";
        if (!info.NeedsLlm)   LlmPath   = "";
    }

    /// <summary>
    /// Seconds of idleness after which the engine hands its graphics memory back (it keeps the model in
    /// RAM, so the next picture is still quick). -1 = keep it (the Lightbox, painting one after another).
    /// </summary>
    public int EngineIdleReleaseSeconds { get; set; } = -1;

    /// <summary>
    /// Stops the picture engine and frees its graphics memory (for the Video Studio, which runs a video
    /// model in its own engine). The next picture simply starts it again.
    /// </summary>
    public void ReleaseEngine()
    {
        _engine?.Stop();
        // The classic engine holds its model inside TalkBuddy: let that go too. Callers only do this
        // while nothing is painting (ModelIsFree / the Lightbox isn't busy).
        _model?.Dispose();
        _model = null;
        _loadedModelPath = null;
        ForceReloadOnNext();
    }

    /// <summary>What painting with this model and the current helper files needs on the graphics card.</summary>
    public long EstimatedNeedBytes(string modelPath) =>
        PictureMemory.PictureNeedBytes(modelPath, VaePath, LlmPath, T5xxlPath, ClipLPath, ClipGPath);

    /// <summary>The engine's last log lines, for the "what went wrong" details.</summary>
    public string EngineLog => _engine?.LogTail(6000) ?? "";

    /// <summary>TalkBuddy's sampler names → the engine's.</summary>
    private static string EngineSampler(string name) => name switch
    {
        "Euler"       => "euler",
        "Heun"        => "heun",
        "DPM2"        => "dpm2",
        "DPM++ 2S a"  => "dpm++2s_a",
        "DPM++ 2M"    => "dpm++2m",
        "DPM++ 2M v2" => "dpm++2mv2",
        "LCM"         => "lcm",
        "TCD"         => "tcd",
        "DDIM"        => "ddim_trailing",
        "ER SDE"      => "er_sde",
        _             => "euler_a",
    };

    /// <summary>A mask as a one-channel (grey) PNG, which is what the engine expects.</summary>
    private static byte[] ToGrayPng(Image<ColorRGB> mask)
    {
        int w = mask.Width, h = mask.Height;
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque));
        var buf = new byte[w * h];
        int i = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                buf[i++] = mask[x, y].R;
        System.Runtime.InteropServices.Marshal.Copy(buf, 0, bmp.GetPixels(), buf.Length);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// The engine's sample_params: sampler, steps and CFG as chosen, plus what the family's recipe adds (its scheduler,
    /// and a step-distilled model's own schedule when the person kept its step count; other counts get the engine's).
    /// </summary>
    internal static JsonObject EngineSampleParams(ImageGenParams p, ImageRecipe? recipe)
    {
        var sample = new JsonObject
        {
            ["sample_method"] = EngineSampler(p.SamplerName),
            ["sample_steps"]  = p.Steps,
            ["guidance"]      = new JsonObject { ["txt_cfg"] = p.CfgScale },
        };
        if (p.UseKarras) sample["scheduler"] = "karras";
        else if (recipe?.Scheduler is { } scheduler) sample["scheduler"] = scheduler;
        if (recipe?.Sigmas is { } sigmas && p.Steps == sigmas.Length - 1)
            sample["custom_sigmas"] = new JsonArray(sigmas.Select(v => (JsonNode)v).ToArray());
        return sample;
    }

    private async Task<byte[]> GenerateWithEngineAsync(ImageGenParams p, int w, int h,
        Image<ColorRGB>? init, Image<ColorRGB>? mask, Image<ColorRGB>? reference, CancellationToken ct)
    {
        var sample = EngineSampleParams(p, _engineRecipe);

        var req = new JsonObject
        {
            ["prompt"]          = p.Prompt,
            ["negative_prompt"] = p.NegativePrompt,
            ["width"]           = w,
            ["height"]          = h,
            ["seed"]            = p.Seed,
            ["batch_count"]     = 1,
            ["output_format"]   = "png",
            ["sample_params"]   = sample,
        };
        var (initB64, maskB64, refB64) = await Task.Run(() => (
            init is null ? null : Convert.ToBase64String(ToPng(init)),
            mask is null ? null : Convert.ToBase64String(ToGrayPng(mask)),
            reference is null ? null : Convert.ToBase64String(ToPng(reference))), ct);
        if (initB64 is not null) { req["init_image"] = initB64; req["strength"] = Math.Clamp(p.Strength, 0.05f, 1f); }
        if (maskB64 is not null) req["mask_image"] = maskB64;
        if (refB64 is not null)  req["ref_images"] = new JsonArray(refB64);

        if (LowVramMode)
            req["vae_tiling_params"] = new JsonObject { ["enabled"] = true };
        if (p.HiresFix)
            req["hires"] = new JsonObject
            {
                ["enabled"] = true, ["upscaler"] = "Latent",
                ["scale"] = p.HiresScale, ["denoising_strength"] = p.HiresDenoising,
            };

        var loras = new JsonArray();
        foreach (var ls in ActiveLoras)
            if (!string.IsNullOrEmpty(ls.FileName) && !string.IsNullOrEmpty(LoraFolder) && File.Exists(Path.Combine(LoraFolder, ls.FileName)))
                loras.Add(new JsonObject { ["path"] = ls.FileName.Replace('\\', '/'), ["multiplier"] = ls.Multiplier });
        if (loras.Count > 0) req["lora"] = loras;

        if (!string.IsNullOrEmpty(ControlNetModelPath) && !string.IsNullOrEmpty(ControlNetImagePath) && File.Exists(ControlNetImagePath))
        {
            var cn = await Task.Run(() => LoadHpphImage(ControlNetImagePath), ct);
            if (cn is not null) req["control_image"] = Convert.ToBase64String(ToPng(cn));
        }

        return await _engine!.GenerateAsync(req, ct,
            progress: (step, total) => ProgressUpdated?.Invoke(step, total),
            stage:    line => StageChanged?.Invoke(line),
            preview:  PreviewReady is null ? null : png => PreviewReady?.Invoke(png));
    }

    /// <summary>Bytes of GPU memory already used by something else (the resident chat model), for the fit test.</summary>
    public long OtherGpuUsageBytes { get; set; }

    /// <summary>True if <see cref="LoadModelAsync"/> would actually (re)load: model, VAE, any encoder or ControlNet changed.</summary>
    public bool NeedsLoad(string fullPath) =>
        !IsModelLoaded || _loadedModelPath != fullPath || _loadedVaePath != VaePath
        || _loadedClipLPath != ClipLPath || _loadedClipGPath != ClipGPath
        || _loadedT5xxlPath != T5xxlPath || _loadedLlmPath != LlmPath
        || _loadedControlNetPath != ControlNetModelPath
        || (UseEngine && (_loadedTokenizerPath != TokenizerPathFor(fullPath) || _loadedExtras != EngineExtras(fullPath).ToString()))
        || (UseEngine && _engine?.ServerReplaced() == true);

    /// <summary>Clears the crash flag on a deliberate app exit (a native call may still be running then).</summary>
    public static void ClearCrashFlag() => DeleteCrashFlag();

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
        _engine?.Dispose();
        _engine = null;
        GC.SuppressFinalize(this);
    }
}

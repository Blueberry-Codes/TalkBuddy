using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddy.Services;

/// <summary>The files one picture model needs. Empty strings mean "not used".</summary>
public sealed record PictureModelFiles(
    string ModelPath,
    bool   DiffusionOnly,
    string Vae        = "",
    string ClipL      = "",
    string ClipG      = "",
    string T5xxl      = "",
    string Llm        = "",
    string ControlNet = "",
    string LoraFolder = "",
    bool   Offload    = false,
    bool   LowVram    = false,
    string ClipVision = "",       // Wan 2.1 14B picture-to-video models
    string HighNoiseModel = "",   // Wan 2.2 14B: the high noise half (ModelPath is the low noise half)
    string EmbeddingsConnectors = "",   // LTX-2.3: the text connectors between Gemma and the model
    string AudioVae = "",               // LTX-2: its sound VAE, so clips come with sound (an AVI)
    string Tokenizer = "",              // MOSS-Image: Qwen3.5's word list (tokenizer.json), which the engine doesn't know by heart
    string Prediction = "",             // "v" for a v-prediction checkpoint (NoobAI v-pred), else the engine's own choice
    string UncondModel = "",            // Ideogram 4: its unconditional half
    string LlmVision = "",              // a GGUF text encoder's vision add-on (mmproj), for Qwen-Image 2.1 and H3 edits
    string ExtraSampleArgs = "");       // sampler settings the engine takes at start (HiDream-O1 Dev's LCM noise)

/// <summary>
/// The built-in picture engine: stable-diffusion.cpp's <c>sd-server</c>, started and owned by TalkBuddy,
/// the same way <see cref="EngineHost"/> runs llama.cpp for chat.
/// <list type="bullet">
/// <item>Listens on 127.0.0.1 only, on a free port. TalkBuddy still never talks to the internet.</item>
/// <item>Engines that know <c>--api-key</c> (newer sd.cpp builds: master-1206 has it, master-1127 doesn't) get a random key for this
/// session, so nothing else on the computer can use them; they also turn away requests from web pages.
/// Older builds run without one (the online helper offers the newer engine).</item>
/// <item>Lives in the same Windows job object as the chat engine, so it closes with TalkBuddy.</item>
/// <item>A model too big for the card, a wrong encoder or a broken file ends only the engine, never
/// TalkBuddy (the classic in-app engine could take the whole app down).</item>
/// <item>One model per start: picking a different model (or encoder, VAE...) restarts the engine.
/// The engine loads the files on the first picture, and reports that as a stage.</item>
/// </list>
/// The engine files come from a TalkBuddy package (a <c>picture-engine</c> folder next to TalkBuddy.exe)
/// or from the online helper's install under <c>%AppData%\TalkBuddy\PictureEngine</c>.
/// </summary>
public sealed class PictureEngineHost : IDisposable
{
    private Process? _proc;
    private readonly StringBuilder _log = new();
    private readonly object _logLock = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public PictureModelFiles? Files { get; private set; }
    public int Port { get; private set; }

    /// <summary>This session's key, sent with every request when the engine was started with it.</summary>
    public string ApiKey { get; } = Guid.NewGuid().ToString("N");

    /// <summary>True when the running engine requires <see cref="ApiKey"/> (it knows <c>--api-key</c>).</summary>
    public bool KeyProtected { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public bool IsRunning => _proc is { HasExited: false } && Files is not null;

    /// <summary>The sd-server this host started, so a newer install can replace it on the next picture.</summary>
    public string? ServerPath { get; private set; }

    /// <summary>A different sd-server is now the one to use (the online helper installed a newer build).</summary>
    public bool ServerReplaced()
    {
        if (ServerPath is null || !IsRunning) return false;
        var now = FindServer();
        if (now is null) return false;
        try { return !string.Equals(Path.GetFullPath(now), Path.GetFullPath(ServerPath), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>
    /// Seconds idle before the engine releases graphics memory (-1 = never). Applies at the next start, and only to builds
    /// before master-1206: newer ones release it after each job by themselves (<see cref="IdleOption"/>).
    /// </summary>
    public int IdleReleaseSeconds { get; set; } = -1;

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "picture-engine.log");

    // ── Finding the engine ──────────────────────────────────────────────────

    private static string ExeName => OperatingSystem.IsWindows() ? "sd-server.exe" : "sd-server";

    /// <summary>The sd-server to use, or null when the picture engine isn't installed.</summary>
    public static string? FindServer()
    {
        var appDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "PictureEngine");
        // The packaged engine and the helper's installs: newest build first (see EngineChoice)
        return EngineChoice.Ordered(Path.Combine(appDir, "picture-engine"), root, ExeName, BuildNumber, RankKind, Fit).FirstOrDefault(File.Exists);
    }

    /// <summary>The build number of the picture engine TalkBuddy would use (1206 for master-1206-...), or 0 when none is
    /// installed or its build isn't known (a packaged copy without build.txt).</summary>
    public static int InstalledBuild() => FindServer() is { } exe ? BuildNumber(EngineChoice.BuildName(exe)) : 0;

    /// <summary>The checks set a made-up installed build here (0: ask the computer, below 0: the build number can't be read).</summary>
    internal static int BuildForChecks { get; set; }

    /// <summary>The installed build, the checks' made-up one, or 0 when that number can't be read.</summary>
    public static int CurrentBuild() => BuildForChecks > 0 ? BuildForChecks : BuildForChecks < 0 ? 0 : InstalledBuild();

    /// <summary>
    /// What to tell the person about this engine and family. <see cref="EngineNotice.BlocksEdit"/> is true only when
    /// the build is known and older than the family: that engine paints Ideogram 4.6 as Ideogram 4 and ignores the
    /// photo (seen on master-1206). An unreadable build is a note, not a stop. The words never mention the online
    /// helper: the Lightbox adds that button only while online features are on.
    /// </summary>
    public readonly record struct EngineNotice(string Text, bool BlocksEdit);

    public static EngineNotice? NoticeFor(ModelArchInfo info)
    {
        if (info.MinEngineBuild <= 0) return null;
        int build = CurrentBuild();
        if (build >= info.MinEngineBuild) return null;
        if (build <= 0)
            return new EngineNotice(
                $"Note: {info.FamilyName} needs picture engine build {info.MinEngineBuild} or newer. "
                + "TalkBuddy can't tell which build this one is. An older one would ignore the picture on an edit, and its words would come out less clean.",
                BlocksEdit: false);
        return new EngineNotice(
            $"Note: {info.FamilyName} needs a newer picture engine (build {info.MinEngineBuild} or newer; this one is {build}). "
            + "This one reads it as an older model: its words come out less clean, and it can't edit with it.",
            BlocksEdit: true);
    }

    /// <summary>True when TalkBuddy should paint with the built-in engine.</summary>
    public static bool ShouldUse(Models.AppSettings s) => !s.ClassicPictureEngine && FindServer() is not null;

    /// <summary>stable-diffusion.cpp's one CUDA build, named "cuda12", is made with CUDA 12.8 (it has code for RTX 50 cards).</summary>
    internal static readonly Version CudaBuild = new(12, 8);

    /// <summary>How well a build runs on this computer (see <see cref="EngineFit"/>).</summary>
    internal static int Fit(string name) => EngineFit.Tier(name, EngineFit.Current, EngineFit.CudaIn(name, CudaBuild));

    /// <summary>For the same build: CUDA first (the newest CUDA first), then Vulkan, ROCm, CPU.</summary>
    internal static int RankKind(string name) => EngineFit.KindThenCuda(KindRank(name), EngineFit.CudaIn(name, CudaBuild));

    internal static int KindRank(string dir)
    {
        var n = Path.GetFileName(dir);
        return n.Contains("cuda", StringComparison.OrdinalIgnoreCase) ? 0
             : n.Contains("vulkan", StringComparison.OrdinalIgnoreCase) ? 1
             : n.Contains("rocm", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
    }

    /// <summary>
    /// How this build lets go of the graphics card when idle, or null when it does so by itself. Builds before master-1206
    /// keep the card copies of weights (kept in RAM) until <c>--weight-staging-ttl</c> runs out. The engine dropped that
    /// option on 2026-11-30 and now hands the card back after each job by itself (measured with build 1206, FastWan: the
    /// card back to 0.8 GB 5 s after a take, with or without an option), and a build refuses to start with an option it
    /// doesn't know. Its newer <c>--weight-residency-ttl</c> would unload from RAM too, so the next job reads the files again:
    /// not wanted here.
    /// </summary>
    internal static string? IdleOption(string server) =>
        EngineHelp.Knows(server, "--weight-staging-ttl") ? "--weight-staging-ttl" : null;

    /// <summary>"master-1127-79dc7ca-cuda12" → 1127, so newer builds win (a folder path or a bare build name).</summary>
    internal static int BuildNumber(string dir)
    {
        var parts = Path.GetFileName(dir).Split('-');
        return parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
    }

    // ── Start / stop ────────────────────────────────────────────────────────

    /// <summary>True when the running engine already has exactly these files.</summary>
    public bool Has(PictureModelFiles files) => IsRunning && Files == files;

    /// <summary>Starts the engine for a model and waits until it answers (the model itself loads on the first picture).</summary>
    public async Task StartAsync(PictureModelFiles files, CancellationToken ct)
    {
        // A helper install must not leave the old sd-server running: the next picture starts the new one.
        if (ServerReplaced()) Stop();
        if (Has(files)) return;
        Stop();
        var server = FindServer() ?? throw new InvalidOperationException(
            "The picture engine isn't installed yet. The online helper can install it, or switch to the classic engine in Settings > Pictures.");

        Port = EngineHost.FreePort();
        var args = new List<string> { "--listen-ip", "127.0.0.1", "--listen-port", Port.ToString() };
        args.AddRange(FileArguments(files));
        void Opt(string flag, string value) { if (!string.IsNullOrEmpty(value)) { args.Add(flag); args.Add(value); } }
        // Weights live in RAM and are copied onto the graphics card as needed; the engine keeps those copies
        // while it runs, so a model that fits loses nothing. When the card is shared (a resident chat model,
        // a game), this was 1.5 to 1.8x faster than letting --auto-fit stream from the model file
        // (measured 2026-11-24, Z-Image Turbo on an RTX 5070 with 4 GB taken by another program).
        args.Add("--offload-to-cpu");
        if (IdleReleaseSeconds >= 0 && await Task.Run(() => IdleOption(server), ct) is { } idle) { args.Add(idle); args.Add(IdleReleaseSeconds.ToString()); }

        // The engine scans a model folder for its own picker; point it at an empty one of ours so it
        // doesn't wander through whatever folder it was started from.
        var catalog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "PictureEngineCatalog");
        try { Directory.CreateDirectory(catalog); Opt("--model-dir", catalog); } catch { }

        // Only this TalkBuddy may use the engine (the chat engine works the same way). Older builds
        // don't know the option and would refuse to start with it.
        KeyProtected = await Task.Run(() => KnowsApiKey(server), ct);
        var shown = new List<string>(args);   // what the log shows: never the key itself
        if (KeyProtected) { args.Add("--api-key"); args.Add(ApiKey); shown.Add("--api-key"); shown.Add("(this session's key)"); }

        var psi = new ProcessStartInfo(server)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(server)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        lock (_logLock)
        {
            _log.Clear();
            _log.AppendLine("> sd-server " + string.Join(' ', shown));
            if (!KeyProtected) _log.AppendLine("TalkBuddy: this picture engine has no --api-key option, so it runs without a key. The online helper can install a newer one.");
        }
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => AppendLog(e.Data);
        proc.ErrorDataReceived  += (_, e) => AppendLog(e.Data);
        proc.Exited += (_, _) => WriteLogFile();
        if (!proc.Start()) throw new InvalidOperationException("The picture engine couldn't start.");
        _proc = proc;
        ServerPath = server;
        EngineHost.JobObject.Adopt(proc);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var started = DateTime.UtcNow;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
            {
                _proc = null;
                WriteLogFile();
                throw new InvalidOperationException(ExplainFailure() ?? "The picture engine closed while starting.");
            }
            try
            {
                using var req = Request(HttpMethod.Get, "/sdcpp/v1/capabilities");
                using var resp = await Http.SendAsync(req, ct);
                if (resp.StatusCode == HttpStatusCode.OK) break;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            if (DateTime.UtcNow - started > TimeSpan.FromSeconds(60))
            {
                Stop();
                throw new InvalidOperationException("The picture engine didn't start within a minute.");
            }
            await Task.Delay(250, ct);
        }
        Files = files;
        WriteLogFile();
    }

    /// <summary>The engine options that name the model's files (the model, its VAE, encoders, word list...).</summary>
    internal static List<string> FileArguments(PictureModelFiles files)
    {
        var args = new List<string>();
        args.AddRange(files.DiffusionOnly ? ["--diffusion-model", files.ModelPath] : ["-m", files.ModelPath]);
        void Opt(string flag, string value) { if (!string.IsNullOrEmpty(value)) { args.Add(flag); args.Add(value); } }
        Opt("--vae", files.Vae);
        Opt("--clip_l", files.ClipL);
        Opt("--clip_g", files.ClipG);
        Opt("--t5xxl", files.T5xxl);
        Opt("--llm", files.Llm);
        Opt("--control-net", files.ControlNet);
        Opt("--clip_vision", files.ClipVision);
        Opt("--high-noise-diffusion-model", files.HighNoiseModel);
        Opt("--embeddings-connectors", files.EmbeddingsConnectors);
        Opt("--audio-vae", files.AudioVae);
        Opt("--tokenizer", files.Tokenizer);
        Opt("--prediction", files.Prediction);
        Opt("--uncond-diffusion-model", files.UncondModel);
        Opt("--llm_vision", files.LlmVision);
        Opt("--extra-sample-args", files.ExtraSampleArgs);
        if (!string.IsNullOrEmpty(files.LoraFolder) && Directory.Exists(files.LoraFolder)) Opt("--lora-model-dir", files.LoraFolder);
        return args;
    }

    public void Stop()
    {
        var p = _proc;
        _proc = null;
        Files = null;
        ServerPath = null;
        if (p is null) return;
        try { if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(5000); } } catch { }
        p.Dispose();
    }

    public void Dispose() => Stop();

    // ── Generating ──────────────────────────────────────────────────────────

    /// <summary>
    /// Submits a picture job and waits for it. <paramref name="progress"/> gets (step, total) while sampling,
    /// <paramref name="stage"/> a plain-English stage line, <paramref name="preview"/> each live preview PNG.
    /// Returns the finished PNG. Cancelling asks the engine to stop at its next checkpoint.
    /// </summary>
    public async Task<byte[]> GenerateAsync(JsonObject request, CancellationToken ct,
        Action<int, int>? progress = null, Action<string>? stage = null, Action<byte[]>? preview = null)
    {
        var result = await RunJobAsync("img_gen", request, ct, progress, stage, preview);
        var img = result?["images"]?[0]?["b64_json"]?.GetValue<string>()
            ?? throw new InvalidOperationException("The picture engine finished without a picture.");
        return Convert.FromBase64String(img);
    }

    /// <summary>A finished video: the whole file (animated WebP, WebM or AVI), its type, frame count and speed.</summary>
    public sealed record VideoResult(byte[] Data, string MimeType, int FrameCount, double Fps);

    /// <summary>
    /// Submits a video job (text to video, or picture to video with <c>init_image</c>) and waits for it.
    /// Ask for <c>"output_format": "webp"</c> to get an animated WebP TalkBuddy can play itself.
    /// </summary>
    public async Task<VideoResult> GenerateVideoAsync(JsonObject request, CancellationToken ct,
        Action<int, int>? progress = null, Action<string>? stage = null, Action<byte[]>? preview = null)
    {
        var result = await RunJobAsync("vid_gen", request, ct, progress, stage, preview);
        var b64 = result?["b64_json"]?.GetValue<string>()
            ?? throw new InvalidOperationException("The engine finished without a video.");
        int frames = result?["frame_count"] is JsonValue fc && fc.TryGetValue<int>(out var f) ? f : 0;
        double fps = result?["fps"] is JsonValue fv && fv.TryGetValue<double>(out var d) ? d : 16;
        return new VideoResult(Convert.FromBase64String(b64), result?["mime_type"]?.GetValue<string>() ?? "", frames, fps);
    }

    /// <summary>Runs one job of the engine's native API ("img_gen" or "vid_gen") and returns its result object.</summary>
    private async Task<JsonNode?> RunJobAsync(string kind, JsonObject request, CancellationToken ct,
        Action<int, int>? progress, Action<string>? stage, Action<byte[]>? preview)
    {
        if (!IsRunning) throw new InvalidOperationException("The picture engine isn't running.");
        if (preview is not null && request["preview"] is null) { request["preview"] = "proj"; request["preview_interval"] = 1; }

        string jobId;
        using (var req = Request(HttpMethod.Post, $"/sdcpp/v1/{kind}", new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json")))
        using (var resp = await Http.SendAsync(req, ct))
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode != HttpStatusCode.Accepted && !resp.IsSuccessStatusCode)
                throw new InvalidOperationException(ExplainError(body) ?? $"The picture engine refused the request ({(int)resp.StatusCode}).");
            jobId = JsonNode.Parse(body)?["id"]?.GetValue<string>()
                ?? throw new InvalidOperationException("The picture engine didn't return a job.");
        }
        AppendLog(JobMark + jobId);

        string lastStage = "";
        string? sampled = null;   // the detail of the last sampling pass seen, once painting has begun
        int lastPreviewStep = -1;
        bool cancelSent = false;
        while (true)
        {
            if (ct.IsCancellationRequested && !cancelSent)
            {
                cancelSent = true;
                try { using var cancel = Request(HttpMethod.Post, $"/sdcpp/v1/jobs/{jobId}/cancel"); using var _ = await Http.SendAsync(cancel); } catch { }
            }
            if (_proc is null || _proc.HasExited)
            {
                Files = null;
                WriteLogFile();
                throw Failure(ExplainFailure() ?? "The picture engine stopped while painting.");
            }

            JsonNode? job;
            try
            {
                using var req = Request(HttpMethod.Get, $"/sdcpp/v1/jobs/{jobId}");
                using var resp = await Http.SendAsync(req);
                job = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
            }
            catch (HttpRequestException) { await Task.Delay(300); continue; }

            var status = job?["status"]?.GetValue<string>() ?? "";
            var prog = job?["progress"];
            if (prog is not null)
            {
                var st = prog["stage"]?.GetValue<string>() ?? "";
                var detail = prog["detail"]?.GetValue<string>() ?? "";
                var line = StageText(st, detail, sampled);
                if (st == "sampling") sampled = detail;
                if (line != lastStage && line.Length > 0) { lastStage = line; stage?.Invoke(line); }
                if (st == "sampling" && prog["completed"] is JsonValue c && prog["total"] is JsonValue t
                    && c.TryGetValue<int>(out var done) && t.TryGetValue<int>(out var total) && total > 0)
                    progress?.Invoke(done, total);
            }
            if (preview is not null && job?["preview"] is JsonObject pv && pv["step"]?.GetValue<int>() is int step
                && step != lastPreviewStep && pv["b64_json"]?.GetValue<string>() is { Length: > 0 } b64)
            {
                lastPreviewStep = step;
                try { preview(Convert.FromBase64String(b64)); } catch { }
            }

            switch (status)
            {
                case "completed":
                    return job?["result"];
                case "cancelled":
                    throw new OperationCanceledException(ct);
                case "failed":
                    var msg = job?["error"]?["message"]?.GetValue<string>() ?? "";
                    await Task.Delay(200);   // let the last log lines arrive
                    WriteLogFile();
                    throw Failure(ExplainFailure() ?? ExplainError(msg) ?? $"The picture engine couldn't paint this: {msg}");
            }
            await Task.Delay(status == "queued" ? 300 : 200);
        }
    }

    /// <summary>A request to the running engine, with this session's key when the engine wants one.</summary>
    private HttpRequestMessage Request(HttpMethod method, string path, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, BaseUrl + path) { Content = content };
        if (KeyProtected) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiKey);
        return req;
    }

    /// <summary>True when this sd-server lists <c>--api-key</c> in its help (see <see cref="EngineHelp"/>). One that
    /// can't be asked runs without a key, as every build before the option did.</summary>
    internal static bool KnowsApiKey(string server) => EngineHelp.PictureEngineTakesKey(server);

    /// <summary>
    /// The engine's stage in plain English. It says "loading" whenever it moves weights onto the card, also after
    /// painting has begun (the VAE before developing, the fine pass's model between two passes; seen with master-1206),
    /// so <paramref name="sampled"/> (the last sampling pass's detail, null before any) tells those apart.
    /// </summary>
    internal static string StageText(string stage, string detail, string? sampled = null) => stage switch
    {
        "loading" when sampled == "high_noise" => "Getting the fine pass ready…",
        "loading" when sampled is not null => "Developing the picture…",
        "loading"      => "Loading the model (the first picture takes longest)…",
        "preparing"    => "Getting ready…",
        "waiting"      => "Waiting for the engine…",
        "conditioning" => "Reading your description…",
        "sampling"     => detail == "high_noise" ? "Painting (rough pass)…" : detail == "low_noise" ? "Painting (fine pass)…" : "Painting…",
        "vae_encode"   => "Reading the photo…",
        "vae_decode"   => "Developing the picture…",
        "upscaling"    => "Adding detail…",
        "encoding"     => "Finishing up…",
        _              => "",
    };

    // ── Diagnostics ─────────────────────────────────────────────────────────

    private void AppendLog(string? line)
    {
        if (line is null) return;
        lock (_logLock)
        {
            _log.AppendLine(line);
            if (_log.Length > 200_000) _log.Remove(0, _log.Length - 150_000);
        }
    }

    public string LogTail(int chars = 4000)
    {
        lock (_logLock) return _log.Length <= chars ? _log.ToString() : _log.ToString(_log.Length - chars, chars);
    }

    private void WriteLogFile()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!); File.WriteAllText(LogPath, LogTail(60_000)); }
        catch { }
    }

    private static string? ExplainError(string body)
    {
        try { if (JsonNode.Parse(body)?["error"] is JsonNode e) body = e is JsonValue ? e.GetValue<string>() : e["message"]?.GetValue<string>() ?? body; }
        catch { }
        return string.IsNullOrWhiteSpace(body) ? null : $"The picture engine said: {body.Trim()}";
    }

    private const string JobMark = "[TalkBuddy] job ";

    /// <summary>The log since the last job started (all of it before the first job).</summary>
    private string LogSinceJob()
    {
        var log = LogTail(60_000);
        int i = log.LastIndexOf(JobMark, StringComparison.Ordinal);
        return i >= 0 ? log[i..] : log;
    }

    private static readonly string[] MemoryWords =
    [
        "out of memory", "cudaMalloc failed", "failed to allocate", "ggml_gallocr",
        // 2026-11-27: weights the last LTX job left on the card starved Gemma on the next one
        "cannot make enough memory available", "allocated capacity check",
    ];

    /// <summary>True when the last job failed because the graphics card ran short of memory.</summary>
    public bool RanShortOfMemory()
    {
        var log = LogSinceJob();
        return MemoryWords.Any(w => log.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private InvalidOperationException Failure(string message) =>
        RanShortOfMemory() ? new PictureEngineMemoryException(message) : new InvalidOperationException(message);

    /// <summary>Turns the engine's last words into a sentence people can act on.</summary>
    public string? ExplainFailure()
    {
        var log = LogSinceJob();
        bool Has(string s) => log.Contains(s, StringComparison.OrdinalIgnoreCase);
        // A build refuses to start with an option it doesn't know, then prints its whole help, whose words would match
        // the lines below (build 1206 dropped --weight-staging-ttl; TalkBuddy 1.1.0 still sent it)
        if (System.Text.RegularExpressions.Regex.Match(log, @"unknown argument:\s*(\S+)") is { Success: true } unknown)
            return $"The picture engine didn't start: this engine build doesn't take the option {unknown.Groups[1].Value} that TalkBuddy gave it, "
                 + "so it may be newer than this TalkBuddy. Updating TalkBuddy fixes it.";
        if (RanShortOfMemory())
            return "The picture didn't fit in your graphics card's memory. Try a smaller size, turn on Low VRAM in the Painting with menu, or use a smaller model.";
        // Qwen-Image 2.1 (and the H3 models) look at the picture to edit through the text encoder's picture reader
        // (--llm_vision); a .gguf encoder without its mmproj leaves that slot empty (seen live 2026-12-11)
        if (Has("missing reference image slots"))
            return "To edit a picture, this model also needs its text encoder's picture reader (an \"mmproj\" file beside the text encoder). The Instruct tab offers it.";
        if (Has("not in model file") || Has("missing tensor") || Has("tensor") && Has("not found"))
            return "This model needs different helper files (text encoder or VAE). Check the encoder and VAE in the Painting with menu.";
        if (Has("unknown model") || Has("unsupported") && Has("version"))
            return "The picture engine doesn't recognise this model. A newer engine (from the online helper) may support it.";
        if (Has("failed to load") || Has("load model") && Has("failed"))
            return "The picture engine couldn't load this model file. It may be damaged, or need different helper files.";
        return null;
    }
}

/// <summary>
/// The engine ran short of graphics memory. Often a fresh start fixes it (weights a finished job left on
/// the card); callers can restart the engine and try once more.
/// </summary>
public sealed class PictureEngineMemoryException(string message) : InvalidOperationException(message);

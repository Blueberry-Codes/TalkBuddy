using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddy.Services;

/// <summary>
/// The built-in engine: llama.cpp's <c>llama-server</c>, started and owned by TalkBuddy.
/// <list type="bullet">
/// <item>Listens on 127.0.0.1 only, on a free port, with a random key for this session, so nothing
/// on the network (or another program on this PC) can use it. TalkBuddy still never talks to the internet.</item>
/// <item>Lives in a Windows job object, so it closes when TalkBuddy closes, even after a crash.</item>
/// <item><c>--fit on</c> sizes graphics-card layers and memory to what's actually free.</item>
/// <item>A crash in the engine (a model too big, a broken file) ends only the engine; TalkBuddy explains it.</item>
/// </list>
/// The engine files come from a TalkBuddy package (an <c>engine</c> folder next to TalkBuddy.exe) or
/// from the online helper's install under <c>%AppData%\TalkBuddy\Engine</c>.
/// </summary>
public sealed class EngineHost : IDisposable
{
    private Process? _proc;
    private readonly StringBuilder _log = new();
    private readonly object _logLock = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public string? ModelPath { get; private set; }
    /// <summary>The vision file the engine was started with (pictures can be shown), or null.</summary>
    public string? ProjectorPath { get; private set; }
    public int Port { get; private set; }
    public string ApiKey { get; } = Guid.NewGuid().ToString("N");
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public bool IsRunning => _proc is { HasExited: false } && ModelPath is not null;

    /// <summary>Raised (on a worker thread) if the engine stops without being asked to.</summary>
    public event Action<string>? Exited;

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "engine.log");

    /// <summary>
    /// llama.cpp programs read any option from a <c>LLAMA_ARG_*</c> environment variable too, including ones TalkBuddy
    /// never wants: <c>LLAMA_ARG_TOOLS=all</c> gives the engine its own file and shell tools, others add MCP servers
    /// or change the address. Someone who uses llama.cpp elsewhere may have them set, so TalkBuddy's copies start
    /// with only the options on their command line.
    /// </summary>
    internal static void OnlyOurOptions(ProcessStartInfo psi)
    {
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("LLAMA_ARG_", StringComparison.OrdinalIgnoreCase)).ToList())
            psi.Environment.Remove(name);
    }

    // ── Finding the engine ──────────────────────────────────────────────────

    /// <summary>The llama-server to use, or null when no engine is installed.</summary>
    public static string? FindServer()
    {
        var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var appDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Engine");
        // The packaged engine and the helper's installs: newest build first (see EngineChoice)
        var candidates = EngineChoice.Ordered(Path.Combine(appDir, "engine"), root, exe, BuildNumber, RankKind, Fit).ToList();
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TalkBuddy", "Tools", "llama.cpp", exe));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>How well a build runs on this computer (see <see cref="EngineFit"/>): llama.cpp's names carry their CUDA version ("b12359-cuda13.5").</summary>
    internal static int Fit(string name) => EngineFit.Tier(name, EngineFit.Current, EngineFit.CudaIn(name));

    /// <summary>For the same build: CUDA first (the newest CUDA first), then Vulkan, then plain CPU.</summary>
    internal static int RankKind(string name) => EngineFit.KindThenCuda(KindRank(name), EngineFit.CudaIn(name));

    /// <summary>For the same build: CUDA first, then Vulkan, then plain CPU.</summary>
    internal static int KindRank(string dir)
    {
        var n = Path.GetFileName(dir);
        return n.Contains("cuda", StringComparison.OrdinalIgnoreCase) ? 0
             : n.Contains("vulkan", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    /// <summary>"b12359-cuda13.5" → 12359, so newer engine builds win (a folder path or a bare build name).</summary>
    internal static int BuildNumber(string dir)
    {
        var name = Path.GetFileName(dir);
        if (name.Length > 1 && name[0] == 'b')
        {
            int end = 1;
            while (end < name.Length && char.IsDigit(name[end])) end++;
            if (int.TryParse(name.AsSpan(1, end - 1), out var n)) return n;
        }
        return 0;
    }

    // ── Start / stop ────────────────────────────────────────────────────────

    /// <summary>The conversation memory (tokens) the running model was started with, 0 when none.</summary>
    public int ContextSize { get; private set; }

    /// <summary>
    /// Starts the engine with a model and waits until it answers. Throws with a plain message on failure.
    /// <paramref name="contextSize"/> 0 or less = automatic (<see cref="ContextPlanner"/>), measured after the
    /// previous model has let go of the card.
    /// </summary>
    /// <param name="projector">A vision file (mmproj) to start with, so the model can be shown pictures; null keeps it off
    /// (it costs graphics memory, so it's started only once a picture is sent).</param>
    public async Task StartAsync(string modelPath, int contextSize, CancellationToken ct, Action<string>? status = null,
        Action<double>? progress = null, string? projector = null)
    {
        Stop();
        ModelFolders.EnsureComplete(modelPath);
        var server = FindServer() ?? throw new InvalidOperationException(
            "The built-in engine isn't installed yet. The online helper can install it, or switch to the classic engine in Settings > Chat.");

        Port = FreePort();
        var tuning = SpeedTuning(modelPath);
        string memoryWhy;
        if (contextSize > 0) { ContextSize = Math.Max(contextSize, 2048); memoryWhy = "set by hand in Settings"; }
        else
        {
            status?.Invoke("Working out how much conversation memory fits…");
            ContextSize = await ContextPlanner.AutomaticAsync(modelPath, ContextPlanner.CacheArgs(tuning.Args), ct);
            ct.ThrowIfCancellationRequested();   // the fit returns quietly on Stop: don't go on to start the engine
            memoryWhy = ContextPlanner.LastReason;
        }
        var args = new List<string>
        {
            "-m", modelPath, "--host", "127.0.0.1", "--port", Port.ToString(), "--api-key", ApiKey,
            "-c", ContextSize.ToString(), "--fit", "on", "-fa", "auto", "--jinja",
            "-np", "1", "--no-webui",
        };
        if (projector is not null) args.AddRange(["--mmproj", projector]);
        else args.Add("--no-mmproj");
        args.AddRange(tuning.Args);
        var psi = new ProcessStartInfo(server)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(server)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        OnlyOurOptions(psi);

        lock (_logLock)
        {
            _log.Clear();
            _log.AppendLine("TalkBuddy tuning: " + tuning.Why);
            _log.AppendLine($"TalkBuddy conversation memory: {ContextSize:N0} tokens ({memoryWhy})");
        }
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => AppendLog(e.Data);
        proc.ErrorDataReceived += (_, e) => AppendLog(e.Data);
        proc.Exited += (_, _) =>
        {
            if (ReferenceEquals(proc, _proc) && ModelPath is not null)
                Exited?.Invoke(ExplainFailure() ?? "The engine stopped unexpectedly.");
            WriteLogFile();
        };
        status?.Invoke($"Starting the engine with {Path.GetFileNameWithoutExtension(modelPath)}…");
        if (!proc.Start()) throw new InvalidOperationException("The engine couldn't start.");
        _proc = proc;
        JobObject.Adopt(proc);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var started = DateTime.UtcNow;
        long fileSize = 1;
        fileSize = Math.Max(1, ModelFolders.ModelSize(modelPath));
        while (true)
        {
            // The engine maps the model file and reads it once; its working set climbs to about the
            // file's size, so working set / file size is an honest "how much is read" measure.
            try
            {
                proc.Refresh();
                progress?.Invoke(Math.Clamp(proc.WorkingSet64 / (double)fileSize, 0, 0.97));
            }
            catch { }
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
            {
                _proc = null;
                WriteLogFile();
                throw new InvalidOperationException(ExplainFailure() ?? "The engine closed while loading the model.");
            }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/health");
                req.Headers.Authorization = new("Bearer", ApiKey);
                using var resp = await Http.SendAsync(req, ct);
                if (resp.StatusCode == HttpStatusCode.OK) break;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            var secs = (int)(DateTime.UtcNow - started).TotalSeconds;
            if (secs > 3) status?.Invoke($"Loading {Path.GetFileNameWithoutExtension(modelPath)}… ({secs}s)");
            await Task.Delay(300, ct);
        }
        ModelPath = modelPath;
        ProjectorPath = projector;
        progress?.Invoke(1);
        WriteLogFile();
    }

    // ── Speed tuning (measured on an RTX 5070 12 GB + 62 GB RAM, 2026-11-25) ──

    /// <summary>
    /// Extra engine options for this model on this PC. Only models bigger than the graphics card get any:
    /// <list type="bullet">
    /// <item>A compressed memory notebook (q8_0 KV cache) frees card memory for more of the model:
    /// gpt-oss-120b 14.8 → 18.6 words/s, Qwen3.8 27B IQ3_S 11.8 → 13.3.</item>
    /// <item>Reading the model into RAM instead of mapping the file lets the card borrow the RAM part
    /// quickly while reading prompts: Qwen3-30B-A3B 910 → 2,300 prompt tokens/s, 27B IQ3_S 346 → 448.
    /// Only when that RAM part fits comfortably: gpt-oss-120b (53 GB in RAM of 62) made the driver fail.</item>
    /// </list>
    /// A model that fits the card gained nothing from either (Qwable 9B: 82 words/s both ways).
    /// </summary>
    public static (List<string> Args, string Why) SpeedTuning(string modelPath)
    {
        var args = new List<string>();
        long size = ModelFolders.ModelSize(modelPath);
        long vram = GpuInfo.CudaGpus.Sum(g => g.VramBytes);
        if (vram <= 0 || size <= 0) return (args, "none (no NVIDIA card, or unknown size)");
        if (size * 1.08 <= vram) return (args, $"none (fits the card: {size >> 20} MiB of {vram >> 20} MiB)");

        args.AddRange(["-ctk", "q8_0", "-ctv", "q8_0"]);
        var why = $"shared model ({size >> 20} MiB, card {vram >> 20} MiB): q8_0 KV cache";
        long ramPart = size - Math.Max(0, vram - (2L << 30));
        long freeRam = FreeRamBytes();
        if (freeRam > 0 && ramPart < freeRam * 0.6)
        {
            args.AddRange(["--load-mode", "none"]);
            why += $"; model read into RAM ({ramPart >> 20} MiB of {freeRam >> 20} MiB free)";
        }
        else
            why += $"; file stays mapped ({ramPart >> 20} MiB in RAM is too much of {freeRam >> 20} MiB free)";
        return (args, why);
    }

    /// <summary>Physical memory free right now (Windows), or 0 when unknown.</summary>
    internal static long FreeRamBytes()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.AvailPhys : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public void Stop()
    {
        var p = _proc;
        _proc = null;
        ModelPath = null;
        ProjectorPath = null;
        if (p is null) return;
        try { if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(5000); } } catch { }
        p.Dispose();
    }

    public void Dispose() => Stop();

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

    /// <summary>Turns the engine's last words into a sentence people can act on.</summary>
    public string? ExplainFailure()
    {
        var log = LogTail(20_000);
        bool Has(string s) => log.Contains(s, StringComparison.OrdinalIgnoreCase);
        // A known family in a newer layout (seen with Kolibri 1.1 on b12359: "check_tensor_dims: tensor
        // 'blk.0.ffn_gate_inp.weight' not found"): the file is fine, the engine is too old for it.
        if (Has("check_tensor_dims") || Has("wrong number of tensors") || Has("missing tensor"))
            return "This model is newer than the built-in engine. The file is fine: a newer engine will run it. " +
                   "In the online helper, Engine > Check for a newer engine (support can take a few days to arrive after a model is released).";
        if (Has("unknown model architecture"))
            return "This engine doesn't know this kind of model yet. A newer engine (from the online helper) may support it.";
        if (Has("unknown type") || Has("invalid ggml type") || Has("tensor type") && Has("not supported"))
            return "This model file uses a format this engine can't read (some special builds need their own version of llama.cpp).";
        if (Has("out of memory") || Has("cudaMalloc failed") || Has("failed to allocate"))
            return "The model didn't fit in memory. Try a smaller model, or close other programs using the graphics card.";
        if (Has("failed to load model") || Has("error loading model"))
            return "The engine couldn't load this model file. It may be damaged or an unsupported kind of model.";
        return null;
    }

    internal static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    // ── Windows job object: the engine closes with TalkBuddy ───────────────

    internal static class JobObject
    {
        private static IntPtr _job;
        private static readonly object Gate = new();

        public static void Adopt(Process p)
        {
            if (!OperatingSystem.IsWindows()) return;
            try
            {
                lock (Gate)
                {
                    if (_job == IntPtr.Zero)
                    {
                        _job = CreateJobObject(IntPtr.Zero, null);
                        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                        {
                            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = 0x2000 }, // KILL_ON_JOB_CLOSE
                        };
                        int len = Marshal.SizeOf(info);
                        var ptr = Marshal.AllocHGlobal(len);
                        try
                        {
                            Marshal.StructureToPtr(info, ptr, false);
                            SetInformationJobObject(_job, 9 /* ExtendedLimitInformation */, ptr, (uint)len);
                        }
                        finally { Marshal.FreeHGlobal(ptr); }
                    }
                    AssignProcessToJobObject(_job, p.Handle);
                }
            }
            catch { /* without the job the engine is still stopped on normal exit */ }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);
        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    }
}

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
    public int Port { get; private set; }
    public string ApiKey { get; } = Guid.NewGuid().ToString("N");
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public bool IsRunning => _proc is { HasExited: false } && ModelPath is not null;

    /// <summary>Raised (on a worker thread) if the engine stops without being asked to.</summary>
    public event Action<string>? Exited;

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "engine.log");

    // ── Finding the engine ──────────────────────────────────────────────────

    /// <summary>The llama-server to use, or null when no engine is installed.</summary>
    public static string? FindServer()
    {
        var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var candidates = new List<string>();
        var appDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        candidates.Add(Path.Combine(appDir, "engine", exe));

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Engine");
        try
        {
            if (Directory.Exists(root))
                candidates.AddRange(Directory.GetDirectories(root)
                    .OrderByDescending(BuildNumber).ThenBy(KindRank).ThenByDescending(d => Directory.GetLastWriteTimeUtc(d))
                    .Select(d => Path.Combine(d, exe)));
        }
        catch { }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TalkBuddy", "Tools", "llama.cpp", exe));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>For the same build: CUDA first, then Vulkan, then plain CPU.</summary>
    private static int KindRank(string dir)
    {
        var n = Path.GetFileName(dir);
        return n.Contains("cuda", StringComparison.OrdinalIgnoreCase) ? 0
             : n.Contains("vulkan", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    /// <summary>"b12359-cuda13.5" → 12359, so newer engine builds win.</summary>
    private static int BuildNumber(string dir)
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

    /// <summary>Starts the engine with a model and waits until it answers. Throws with a plain message on failure.</summary>
    public async Task StartAsync(string modelPath, int contextSize, CancellationToken ct, Action<string>? status = null,
        Action<double>? progress = null)
    {
        Stop();
        ModelFolders.EnsureComplete(modelPath);
        var server = FindServer() ?? throw new InvalidOperationException(
            "The built-in engine isn't installed yet. The online helper can install it, or switch to the classic engine in Settings > Chat.");

        Port = FreePort();
        var args = new List<string>
        {
            "-m", modelPath, "--host", "127.0.0.1", "--port", Port.ToString(), "--api-key", ApiKey,
            "-c", Math.Max(contextSize, 2048).ToString(), "--fit", "on", "-fa", "auto", "--jinja",
            "-np", "1", "--no-webui", "--no-mmproj",
        };
        var psi = new ProcessStartInfo(server)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(server)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        lock (_logLock) _log.Clear();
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
        progress?.Invoke(1);
        WriteLogFile();
    }

    public void Stop()
    {
        var p = _proc;
        _proc = null;
        ModelPath = null;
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

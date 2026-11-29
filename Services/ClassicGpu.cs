using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace TalkBuddy.Services;

/// <summary>
/// Lets the classic (in-app) engines use an NVIDIA graphics card on ordinary PCs.
/// <para>
/// LLamaSharp and StableDiffusion.NET only switch CUDA on when they find an installed CUDA toolkit (a
/// developer kit most people don't have), so on a normal PC with just the graphics driver both ran on the
/// processor (measured 2026-11-25 on an RTX 5070: classic chat ~7 words/s, 0 layers on the card). Their
/// CUDA builds only need three runtime files (cudart, cuBLAS, cuBLASLt) next to the driver. This class
/// finds those files and points the engines at their CUDA builds.
/// </para>
/// <para>
/// Where the runtime files come from, in order: a <c>cuda-runtime</c> folder next to TalkBuddy (for packages
/// meant for PCs that never go online), TalkBuddy's own copy in %LocalAppData%\TalkBuddy\CudaRuntime, an
/// installed CUDA toolkit, then the built-in engines' folders (the online helper installs the same files with them). Everything is test-loaded first; when anything is
/// missing the engines keep their own choice (Vulkan or the processor), exactly as before.
/// </para>
/// </summary>
public static class ClassicGpu
{
    private static readonly object Gate = new();
    private static bool _chatDone, _picturesDone;

    /// <summary>What the classic chat engine will use, in plain words (for diagnostics).</summary>
    public static string ChatStatus { get; private set; } = "not started yet";
    /// <summary>What the classic picture engine will use, in plain words (for diagnostics).</summary>
    public static string PictureStatus { get; private set; } = "not started yet";
    /// <summary>True when the classic picture engine was pointed at CUDA here (first picture may warm up slowly).</summary>
    public static bool PicturesOnCuda { get; private set; }

    [DllImport("nvcuda.dll")]
    private static extern int cuDriverGetVersion(out int version);

    /// <summary>The NVIDIA driver's CUDA version as major*1000 + minor*10 (13050 = 13.5), or 0 without one.</summary>
    public static int DriverCudaVersion()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try { return cuDriverGetVersion(out var v) == 0 ? v : 0; }
        catch { return 0; }   // no NVIDIA driver (DllNotFoundException) or a broken one
    }

    private static string NativeDir => Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");

    private static bool HasRuntime(string dir, int major) =>
        File.Exists(Path.Combine(dir, $"cudart64_{major}.dll"))
        && File.Exists(Path.Combine(dir, $"cublas64_{major}.dll"))
        && File.Exists(Path.Combine(dir, $"cublasLt64_{major}.dll"));

    /// <summary>
    /// TalkBuddy's own copy of the CUDA runtime on this PC: %LocalAppData%\TalkBuddy\CudaRuntime\{12,13}.
    /// </summary>
    public static string CudaRuntimeFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "CudaRuntime");

    /// <summary>A folder holding the CUDA <paramref name="major"/> runtime files, or null.</summary>
    public static string? FindRuntime(int major)
    {
        var candidates = new List<string>();
        var appDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        candidates.Add(Path.Combine(appDir, "cuda-runtime", major.ToString()));
        candidates.Add(Path.Combine(appDir, "cuda-runtime"));
        // TalkBuddy's own copy for this PC, shared by every TalkBuddy copy on it (CudaRuntimeFolder).
        candidates.Add(Path.Combine(CudaRuntimeFolder, major.ToString()));
        try
        {
            foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
                if (e.Key is string name && name.StartsWith("CUDA_PATH", StringComparison.OrdinalIgnoreCase) && e.Value is string root)
                {
                    candidates.Add(Path.Combine(root, "bin", "x64"));
                    candidates.Add(Path.Combine(root, "bin"));
                }
        }
        catch { }
        candidates.Add(Path.Combine(appDir, "engine"));
        candidates.Add(Path.Combine(appDir, "picture-engine"));
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy");
        foreach (var sub in new[] { "Engine", "PictureEngine" })
        {
            try
            {
                var root = Path.Combine(appData, sub);
                if (Directory.Exists(root))
                    candidates.AddRange(Directory.GetDirectories(root).Where(d => !d.Contains(".installing", StringComparison.OrdinalIgnoreCase))
                                                 .OrderByDescending(Directory.GetLastWriteTimeUtc));
            }
            catch { }
        }
        return candidates.FirstOrDefault(d => { try { return Directory.Exists(d) && HasRuntime(d, major); } catch { return false; } });
    }

    /// <summary>Puts a folder first on this process's DLL search path (nothing outside TalkBuddy changes).</summary>
    private static void AddToPath(string dir)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Split(';').Contains(dir, StringComparer.OrdinalIgnoreCase))
            Environment.SetEnvironmentVariable("PATH", dir + ";" + path);
    }

    /// <summary>
    /// Call before anything touches LLamaSharp's native code (LLamaSharpBackend's static constructor does).
    /// Picks LLamaSharp's CUDA 13 build on CUDA 13 drivers, CUDA 12 otherwise, when its runtime files exist.
    /// </summary>
    public static void ConfigureChat()
    {
        lock (Gate)
        {
            if (_chatDone) return;
            _chatDone = true;
            try
            {
                int driver = DriverCudaVersion();
                if (driver <= 0) { ChatStatus = "no NVIDIA driver: LLamaSharp picks Vulkan or the processor itself"; return; }
                int driverMajor = driver / 1000;
                foreach (var major in driverMajor >= 13 ? new[] { 13, 12 } : new[] { 12 })
                {
                    var build = Path.Combine(NativeDir, $"cuda{major}");
                    if (!File.Exists(Path.Combine(build, "llama.dll"))) continue;
                    var runtime = FindRuntime(major);
                    if (runtime is null) continue;
                    AddToPath(runtime);
                    // The CUDA builds have no CPU helper of their own: load the best one for this processor first.
                    foreach (var avx in new[] { "avx512", "avx2", "avx", "noavx" })
                        if (NativeLibrary.TryLoad(Path.Combine(NativeDir, avx, "ggml-cpu.dll"), out _)) break;
                    // Test before committing: once LLamaSharp loads a library it can't switch to another.
                    if (!NativeLibrary.TryLoad(Path.Combine(build, "ggml-cuda.dll"), out _)
                        || !NativeLibrary.TryLoad(Path.Combine(build, "llama.dll"), out _)) continue;
                    var mtmd = Path.Combine(build, "mtmd.dll");
                    LLama.Native.NativeLibraryConfig.All.WithLibrary(Path.Combine(build, "llama.dll"), File.Exists(mtmd) ? mtmd : null);
                    ChatStatus = $"graphics card (CUDA {major}), runtime from {runtime}";
                    return;
                }
                ChatStatus = "NVIDIA card found but no CUDA runtime files: LLamaSharp picks Vulkan or the processor itself";
            }
            catch (Exception ex) { ChatStatus = "couldn't set up the graphics card: " + ex.Message; }
        }
    }

    /// <summary>
    /// Call before StableDiffusion.NET's first native call (ImageGenService does, on the first classic model load).
    /// Registers a CUDA 12 backend when the runtime files exist and StableDiffusion.NET didn't find a toolkit itself.
    /// </summary>
    public static void ConfigurePictures()
    {
        lock (Gate)
        {
            if (_picturesDone) return;
            _picturesDone = true;
            try
            {
                // A toolkit StableDiffusion.NET detects itself is only useful if its build for that CUDA
                // version is here (a CUDA 13 toolkit points it at a "cuda13" build it doesn't ship).
                var own = StableDiffusion.NET.Backends.CudaBackend;
                if (own.IsAvailable)
                {
                    if (!string.IsNullOrEmpty(own.PathPart) && File.Exists(Path.Combine(NativeDir, own.PathPart, "stable-diffusion.dll")))
                    { PictureStatus = $"graphics card (CUDA toolkit found, {own.PathPart})"; PicturesOnCuda = true; return; }
                    own.IsEnabled = false;   // fall through to our CUDA 12 backend below
                }
                int driver = DriverCudaVersion();
                if (driver < 12000) { PictureStatus = "processor (no NVIDIA driver with CUDA 12 or newer)"; return; }
                var build = Path.Combine(NativeDir, "cuda12");
                if (!File.Exists(Path.Combine(build, "stable-diffusion.dll"))) { PictureStatus = "processor (no CUDA build installed)"; return; }
                var runtime = FindRuntime(12);
                if (runtime is null) { PictureStatus = "processor (no CUDA 12 runtime files found)"; return; }
                AddToPath(runtime);
                if (!NativeLibrary.TryLoad(Path.Combine(runtime, "cudart64_12.dll"), out _)) { PictureStatus = "processor (CUDA runtime didn't load)"; return; }
                StableDiffusion.NET.Backends.RegisterBackend(new RuntimeCudaBackend());
                PicturesOnCuda = true;
                PictureStatus = $"graphics card (CUDA 12), runtime from {runtime}";
            }
            catch (Exception ex) { PictureStatus = "processor (couldn't set up the graphics card: " + ex.Message + ")"; }
        }
    }

    /// <summary>StableDiffusion.NET's own CUDA backend, minus its toolkit check (it sits one step above it).</summary>
    private sealed class RuntimeCudaBackend : StableDiffusion.NET.IBackend
    {
        public bool IsEnabled { get; set; } = true;
        public int Priority { get; set; } = 11;
        public bool IsAvailable => true;
        public string PathPart => "cuda12";
    }
}

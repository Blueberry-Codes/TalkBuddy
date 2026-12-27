using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TalkBuddy.Services;

/// <summary>
/// Which engine builds suit this computer, so <see cref="EngineChoice"/> ranks "runs here, on the graphics card"
/// before "newest". With several kinds side by side (a package with CUDA 13, CUDA 12, Vulkan and CPU builds, or
/// helper installs from before a new graphics card), a newer build that can't use this card must not win:
/// a CUDA build on an AMD card runs on the processor, and a CUDA 12.4 build has no code for RTX 50 cards.
/// <para>Tiers, best first. With an NVIDIA card: a CUDA build its driver can run (the driver's CUDA major
/// version at least the build's; RTX 50 cards, compute capability 12, need a build made with CUDA 12.8 or
/// newer), then Vulkan, then the processor, then CUDA builds it can't run. When the compute capability wasn't
/// read and the driver is CUDA 12.8 or newer, a build from before 12.8 is treated the same way: that driver
/// can belong to an RTX 50. nvidia-smi prints the CUDA version and the compute capability as two separate
/// queries, so a failed second query used to skip the rule. Without an NVIDIA card: Vulkan (and ROCm on an
/// AMD card), then the processor, then CUDA.</para>
/// </summary>
public static class EngineFit
{
    /// <summary>What matters here about this computer: the NVIDIA driver's CUDA version (null: no NVIDIA card),
    /// the highest compute capability among its NVIDIA cards (0 when unknown), and whether it has an AMD card.</summary>
    public sealed record Hardware(Version? Cuda, double ComputeCapability, bool Amd);

    /// <summary>The checks set a made-up computer here (never this one's).</summary>
    internal static Hardware? ForChecks { get; set; }

    private static readonly object Gate = new();
    private static Hardware? _detected;

    /// <summary>This computer, read once (nvidia-smi twice, about 0.1 s). The two facts do not share a query.</summary>
    public static Hardware Current
    {
        get
        {
            if (ForChecks is { } fake) return fake;
            lock (Gate) return _detected ??= Detect();
        }
    }

    public const int Native = 0, OtherGraphics = 1, Processor = 2, WontRun = 3;

    /// <summary>
    /// An NVIDIA driver whose version couldn't be read (nvidia-smi missing, or stalled after a driver reset, while the
    /// driver's nvcuda.dll is there). CUDA builds still rank first. This version is 999.0, so an unread compute
    /// capability does not trust a build from before CUDA 12.8.
    /// </summary>
    public static readonly Version UnknownDriver = new(999, 0);

    /// <summary>
    /// How well a build runs here (<see cref="Native"/> best), from its name: "b12359-cuda13.5",
    /// "master-1206-baf0da0-cuda12", "...-vulkan", "...-rocm", "...-cpu". <paramref name="cuda"/> is the CUDA version
    /// the build was made with (see <see cref="CudaIn"/>), when it is a CUDA build.
    /// </summary>
    public static int Tier(string name, Hardware hw, Version? cuda)
    {
        bool isCuda = name.Contains("cuda", StringComparison.OrdinalIgnoreCase);
        bool isVulkan = name.Contains("vulkan", StringComparison.OrdinalIgnoreCase);
        bool isRocm = name.Contains("rocm", StringComparison.OrdinalIgnoreCase) || name.Contains("hip", StringComparison.OrdinalIgnoreCase);
        if (hw.Cuda is { } driver)
        {
            if (isCuda) return Runs(driver, hw.ComputeCapability, cuda) ? Native : WontRun;
            if (isVulkan) return OtherGraphics;
            if (isRocm) return hw.Amd ? OtherGraphics : WontRun;
            return Processor;
        }
        if (isVulkan) return Native;
        if (isRocm) return hw.Amd ? Native : WontRun;
        return isCuda ? WontRun : Processor;   // a CUDA build would fall back to the processor at best
    }

    // The driver runs builds of its own CUDA major version and older. RTX 50 cards (compute 12.x) have code only in
    // builds made with 12.8 or newer. Compute 0 means the capability wasn't read: a driver at 12.8 or newer (and
    // UnknownDriver, which is 999.0) can still be an RTX 50, so a pre-12.8 build is not trusted then either.
    private static bool Runs(Version driver, double computeCapability, Version? build)
    {
        if (build is null) return true;   // a CUDA build that doesn't say which: assume it fits
        if (build.Major > driver.Major) return false;
        bool mightBeRtx50 = computeCapability >= 12 || (computeCapability <= 0 && driver >= new Version(12, 8));
        return !mightBeRtx50 || build >= new Version(12, 8);
    }

    private static readonly Regex CudaVersion = new(@"cuda-?(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// The CUDA version a build's name says it was made with: "cuda13.5" is 13.5; a bare "cuda12" is
    /// <paramref name="bareMajor"/> when given for that major (stable-diffusion.cpp's "cuda12" is 12.8), else 12.0.
    /// Null for a build that isn't CUDA.
    /// </summary>
    public static Version? CudaIn(string name, Version? bareMajor = null)
    {
        var m = CudaVersion.Match(name);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var major)) return null;
        if (m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var minor)) return new Version(major, minor);
        return bareMajor is { } bare && bare.Major == major ? bare : new Version(major, 0);
    }

    /// <summary>A rank for the same build in different kinds: newer CUDA first (CUDA 13.5 before 12.4), then the rest by <paramref name="kind"/>.</summary>
    public static int KindThenCuda(int kind, Version? cuda) => cuda is { } v ? kind * 10000 - (v.Major * 100 + v.Minor) : kind * 10000;

    private static Hardware Detect()
    {
        Version? cuda = null;
        double compute = 0;
        var top = NvidiaSmi("");
        var m = Regex.Match(top, @"CUDA (?:UMD )?Version:\s*(\d+)\.(\d+)");   // newer drivers say "CUDA UMD Version: 13.5"
        if (m.Success) cuda = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        else if (HasNvidiaDriver()) cuda = UnknownDriver;   // the card is there, only its tool didn't answer
        if (cuda is not null)
            foreach (var line in NvidiaSmi("--query-gpu=compute_cap --format=csv,noheader").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var cc)) compute = Math.Max(compute, cc);
        bool amd = false;
        try { amd = GpuInfo.DiscreteGpus.Any(g => g.Vendor == GpuVendor.Amd); } catch { }
        return new Hardware(cuda, compute, amd);
    }

    // The NVIDIA driver puts nvcuda.dll in System32 (Windows only; elsewhere the answer is no)
    private static bool HasNvidiaDriver()
    {
        try { return OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll")); }
        catch { return false; }
    }

    // nvidia-smi's output, or "" (no NVIDIA driver, or it hung: a driver reset can stall it)
    private static string NvidiaSmi(string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("nvidia-smi", arguments)
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            });
            if (p is null) return "";
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(entireProcessTree: true); } catch { } return ""; }
            return read.Wait(1000) ? read.Result : "";
        }
        catch { return ""; }
    }
}

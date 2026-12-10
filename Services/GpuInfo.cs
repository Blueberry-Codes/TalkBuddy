using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TalkBuddy.Services;

public enum GpuVendor { Nvidia, Amd, Intel, Apple, Unknown }

public sealed record DiscreteGpu(string Name, long VramBytes, int DeviceIndex, GpuVendor Vendor);

public static class GpuInfo
{
    private static List<DiscreteGpu>? _detected; // null = not yet detected

    private static readonly object DetectGate = new();

    public static IReadOnlyList<DiscreteGpu> DiscreteGpus
    {
        get
        {
            if (_detected is { } known) return known;
            lock (DetectGate) return _detected ??= DetectAll();
        }
    }

    /// <summary>
    /// NVIDIA GPUs only, ordered by nvidia-smi DeviceIndex. The app ships only the CUDA backend,
    /// so these list positions match CUDA device ordinals (unlike DiscreteGpus, which is sorted by VRAM).
    /// </summary>
    public static IReadOnlyList<DiscreteGpu> CudaGpus
    {
        get
        {
            var list = new List<DiscreteGpu>();
            foreach (var g in DiscreteGpus)
                if (g.Vendor == GpuVendor.Nvidia) list.Add(g);
            list.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return list;
        }
    }

    // Force re-detection (e.g. after hardware change)
    public static void Invalidate() => _detected = null;

    // Back-compat: single best GPU VRAM in bytes
    public static long DedicatedVramBytes
    {
        get
        {
            long max = 0;
            foreach (var g in DiscreteGpus)
                if (g.VramBytes > max) max = g.VramBytes;
            return max;
        }
    }

    /// <summary>
    /// Graphics cards the engines can actually use: the NVIDIA ones when there are any (CUDA can't use
    /// a Radeon built into the processor), otherwise every discrete card.
    /// </summary>
    public static IReadOnlyList<DiscreteGpu> UsableGpus => CudaGpus.Count > 0 ? CudaGpus : DiscreteGpus;

    public static string VramLabel
    {
        get
        {
            var gpus = UsableGpus;
            if (gpus.Count == 0) return "VRAM: no discrete GPU detected";
            if (gpus.Count == 1) return $"Detected: {gpus[0].Name}  ({Gb(gpus[0].VramBytes)} VRAM)";
            long total = 0;
            foreach (var g in gpus) total += g.VramBytes;
            return $"Detected: {gpus.Count} GPUs  ({Gb(total)} total VRAM)";
        }
    }

    // Returns (badge emoji, tooltip text) for model picker fit hints.
    public static (string Badge, string Tip) FitHint(long fileSizeBytes)
    {
        if (fileSizeBytes <= 0) return ("", "");
        var gpus = UsableGpus;
        if (gpus.Count == 0) return ("", "");

        long needed = (long)(fileSizeBytes * 1.15); // 15% overhead for KV cache / activations

        long bestSingle = 0;
        long totalVram  = 0;
        foreach (var g in gpus)
        {
            if (g.VramBytes > bestSingle) bestSingle = g.VramBytes;
            totalVram += g.VramBytes;
        }

        if (bestSingle >= needed)
            return ("✅", $"Fits on one GPU: model needs ~{Gb(needed)}, VRAM is {Gb(bestSingle)}");
        if (gpus.Count > 1 && totalVram >= needed)
            return ("✅", $"Fits across {gpus.Count} GPUs: needs ~{Gb(needed)}, total VRAM is {Gb(totalVram)}");
        double ratio = (double)bestSingle / needed;
        return ratio >= 0.5
            ? ("⚠️", $"Tight: model needs ~{Gb(needed)}, best GPU has {Gb(bestSingle)}")
            : ("❌",  $"May not fit: model needs ~{Gb(needed)}, best GPU has {Gb(bestSingle)}");
    }

    private static string Gb(long b) => $"{b / 1_073_741_824.0:F1} GB";

    // ── Platform dispatch ─────────────────────────────────────────────────────

    private static List<DiscreteGpu> DetectAll()
    {
        if (OperatingSystem.IsWindows()) return DetectWindows();
        if (OperatingSystem.IsLinux())   return DetectLinux();
        if (OperatingSystem.IsMacOS())   return DetectMac();
        return [];
    }

    // ── Windows ──────────────────────────────────────────────────────────────

    [SupportedOSPlatform("windows")]
    private static List<DiscreteGpu> DetectWindows()
    {
        var result = new List<DiscreteGpu>();

        // 1. NVIDIA via nvidia-smi: most accurate source for NVIDIA cards on all platforms
        var nvGpus = TryNvidiaSmi();
        result.AddRange(nvGpus);

        // 2. Registry for AMD / Intel discrete: filtered to exclude integrated GPUs
        var regGpus = ReadRegistryGpus(skipNvidia: nvGpus.Count > 0);
        result.AddRange(regGpus);

        result.Sort((a, b) => b.VramBytes.CompareTo(a.VramBytes));
        return result;
    }

    // nvidia-smi works on Windows, Linux, and anywhere drivers are installed.
    private static List<DiscreteGpu> TryNvidiaSmi()
    {
        var result = new List<DiscreteGpu>();
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo("nvidia-smi",
                    "--query-gpu=name,memory.total --format=csv,noheader,nounits")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                }
            };
            proc.Start();
            // Read asynchronously so the 5 s timeout actually applies to a hung nvidia-smi
            var readTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return result; // treat as no NVIDIA info
            }
            if (!readTask.Wait(2000)) return result;
            string output = readTask.Result;

            int idx = 0;
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                // "NVIDIA GeForce RTX 5070, 12288"   (memory in MiB)
                var parts = line.Split(',', 2);
                if (parts.Length != 2) continue;
                string name = parts[0].Trim();
                if (!long.TryParse(parts[1].Trim(), out long mib)) continue;
                result.Add(new DiscreteGpu(name, mib * 1024 * 1024, idx++, GpuVendor.Nvidia));
            }
        }
        catch { /* nvidia-smi not found or failed: silently skip */ }
        return result;
    }

    private const string _classKey =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    [SupportedOSPlatform("windows")]
    private static List<DiscreteGpu> ReadRegistryGpus(bool skipNvidia)
    {
        var result = new List<DiscreteGpu>();
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(_classKey, writable: false);
            if (cls == null) return result;

            int idx = 0;
            foreach (var name in cls.GetSubKeyNames())
            {
                if (!int.TryParse(name, out _)) continue;
                using var dev = cls.OpenSubKey(name, writable: false);
                if (dev == null) continue;

                string devName = dev.GetValue("DriverDesc") as string ?? "";
                if (string.IsNullOrEmpty(devName))
                    devName = dev.GetValue("HardwareInformation.ChipType") as string ?? "";

                if (IsIntegratedGpu(devName)) continue;
                if (skipNvidia && devName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) continue;

                long bytes = dev.GetValue("HardwareInformation.MemorySize") switch
                {
                    long   l                    => l,
                    ulong  u                    => (long)u,
                    int    i                    => (long)(uint)i,
                    uint   u                    => (long)u,
                    byte[] b when b.Length == 8 => BitConverter.ToInt64(b, 0),
                    byte[] b when b.Length == 4 => (long)BitConverter.ToUInt32(b, 0),
                    _                           => 0L,
                };

                if (bytes < 512L * 1024 * 1024) continue; // skip < 512 MB: likely shared/bogus

                var vendor = devName.Contains("AMD",    StringComparison.OrdinalIgnoreCase) ||
                             devName.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                           ? GpuVendor.Amd
                           : devName.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                           ? GpuVendor.Intel
                           : GpuVendor.Unknown;

                result.Add(new DiscreteGpu(devName, bytes, idx++, vendor));
            }
        }
        catch { }
        return result;
    }

    // Known integrated GPU name patterns: skip these in registry scan
    internal static bool IsIntegratedGpu(string name) =>
        string.IsNullOrEmpty(name) ||
        IsAmdProcessorGraphics(name) ||
        name.Contains("Intel UHD",         StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel Iris",        StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel HD Graphics", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel(R) UHD",      StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel(R) Iris",     StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Microsoft Basic",   StringComparison.OrdinalIgnoreCase) ||
        name.Contains("RemoteFX",          StringComparison.OrdinalIgnoreCase);

    // AMD's graphics built into Ryzen processors: "AMD Radeon(TM) Graphics", "AMD Radeon(TM) 780M Graphics",
    // "AMD Radeon(TM) Vega 8 Graphics", "AMD Radeon R7 Graphics". Cards say RX, Pro or VII ("AMD Radeon RX 7800 XT").
    private static bool IsAmdProcessorGraphics(string name) =>
        name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
        && name.TrimEnd().EndsWith("Graphics", StringComparison.OrdinalIgnoreCase)
        && !System.Text.RegularExpressions.Regex.IsMatch(name, @"\b(RX|Pro|VII)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // ── Linux ─────────────────────────────────────────────────────────────────

    [SupportedOSPlatform("linux")]
    private static List<DiscreteGpu> DetectLinux()
    {
        var result = new List<DiscreteGpu>();

        result.AddRange(TryNvidiaSmi()); // NVIDIA

        // AMD: read dedicated VRAM from sysfs DRM entries
        try
        {
            const string drmDir = "/sys/class/drm";
            if (Directory.Exists(drmDir))
            {
                int idx = 0;
                foreach (var card in Directory.GetDirectories(drmDir, "card*"))
                {
                    var vramFile = Path.Combine(card, "device", "mem_info_vram_total");
                    if (!File.Exists(vramFile)) continue;
                    if (!long.TryParse(File.ReadAllText(vramFile).Trim(), out long vram)) continue;
                    if (vram < 512L * 1024 * 1024) continue;
                    var labelFile = Path.Combine(card, "device", "label");
                    string cardName = File.Exists(labelFile)
                        ? File.ReadAllText(labelFile).Trim()
                        : $"AMD GPU {idx}";
                    result.Add(new DiscreteGpu(cardName, vram, idx++, GpuVendor.Amd));
                }
            }
        }
        catch { }

        result.Sort((a, b) => b.VramBytes.CompareTo(a.VramBytes));
        return result;
    }

    // ── macOS ─────────────────────────────────────────────────────────────────

    [SupportedOSPlatform("macos")]
    private static List<DiscreteGpu> DetectMac()
    {
        // Apple Silicon uses unified memory: the full RAM pool is available to Metal.
        // Report total available RAM so the Auto algorithm sees the correct budget.
        long totalRam = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return [new DiscreteGpu("Apple Unified Memory", totalRam, 0, GpuVendor.Apple)];
    }
}

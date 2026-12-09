using System.Diagnostics;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Installs TalkBuddy's built-in engine (llama.cpp's llama-server) from llama.cpp's official GitHub
/// releases into %AppData%\TalkBuddy\Engine\{build}-{kind}, where TalkBuddy looks for it.
/// <list type="bullet">
/// <item>Understands llama.cpp's v1.0.0+ releases, which carry only a pointer (nightly-tag.txt) to the
/// build that holds the downloads.</item>
/// <item>Picks the build that suits this computer: CUDA 13 or 12 for NVIDIA (from the driver's CUDA
/// version, so new cards like the RTX 50 series get kernels built for them), Vulkan for AMD and Intel
/// graphics, plain CPU otherwise. Never an ARM build on an x64 PC.</item>
/// <item>Downloads only from GitHub, to ".part" files, and replaces nothing until the new engine is complete.</item>
/// </list>
/// </summary>
public sealed class EngineInstaller
{
    public event Action<string>? Log;
    public event Action<double>? Progress;   // 0..1 for the current download

    private static readonly HttpClient Api = CreateApi();

    public static string EngineRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Engine");

    /// <summary>
    /// Removes work folders left by installs that were interrupted (closed, power cut) more than six hours ago. Each
    /// install unpacks into a folder of its own, so a later install no longer reuses (and so cleans up) an old one.
    /// </summary>
    private static void CleanStaleWork(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root, "*.installing*"))
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromHours(6))
                    try { Directory.Delete(dir, recursive: true); } catch { }
        }
        catch { }
    }

    /// <summary>The newest installed engine's llama-server.exe, or null.</summary>
    public static string? Installed()
    {
        try
        {
            if (!Directory.Exists(EngineRoot)) return null;
            return Directory.GetDirectories(EngineRoot)
                .Where(d => !d.Contains(".installing", StringComparison.OrdinalIgnoreCase))   // still unpacking (or left from an interrupted install)
                .OrderByDescending(BuildNumber).ThenBy(KindRank).ThenByDescending(Directory.GetLastWriteTimeUtc)
                .Select(d => Path.Combine(d, "llama-server.exe"))
                .FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    /// <summary>For the same build: CUDA first, then Vulkan, then plain CPU.</summary>
    public static int KindRank(string dir)
    {
        var n = Path.GetFileName(dir);
        return n.Contains("cuda", StringComparison.OrdinalIgnoreCase) ? 0
             : n.Contains("vulkan", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    public static int BuildNumber(string dir)
    {
        var m = Regex.Match(Path.GetFileName(dir), @"^b(\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    private static HttpClient CreateApi()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy-Online");
        c.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        return c;
    }

    // ── Which build suits this computer ─────────────────────────────────────

    public sealed record Variant(string Kind, string Label, string Description);

    /// <summary>Reads the NVIDIA driver's CUDA version (e.g. 13.1) from nvidia-smi; null when there's no NVIDIA card.</summary>
    public static Version? NvidiaCudaVersion()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p is null) return null;
            // Read alongside the wait: ReadToEnd first would wait forever on a hung nvidia-smi (a driver reset)
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
            var output = read.Wait(1000) ? read.Result : "";
            // Newer drivers print "CUDA UMD Version: 13.5" (the old "CUDA Version" is deprecated).
            var m = Regex.Match(output, @"CUDA (?:UMD )?Version:\s*(\d+)\.(\d+)");
            return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
        }
        catch { return null; }
    }

    public static Variant DetectVariant()
    {
        var cuda = NvidiaCudaVersion();
        if (cuda is { Major: >= 13 }) return new("cuda-13", "cuda13", "NVIDIA graphics card (CUDA 13)");
        if (cuda is { Major: 12 }) return new("cuda-12", "cuda12", "NVIDIA graphics card (CUDA 12)");
        // AMD and Intel graphics: Vulkan works on nearly all of them. Plain CPU if even that fails later.
        return new("vulkan", "vulkan", "Graphics card (Vulkan)");
    }

    // ── Finding the downloads ───────────────────────────────────────────────

    /// <param name="Sha256">The checksum GitHub publishes for the file ("digest": "sha256:..."), as lowercase hex;
    /// null when the release predates GitHub's checksums.</param>
    private sealed record Asset(string Name, string Url, long Size, string? Sha256 = null);
    private sealed record Release(string Tag, List<Asset> Assets);

    private async Task<Release> ResolveReleaseAsync(CancellationToken ct)
    {
        Log?.Invoke("Asking GitHub for the newest llama.cpp release…");
        var latest = await GetReleaseAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases/latest", ct);
        if (latest.Assets.Any(a => a.Name.Contains("bin-win", StringComparison.OrdinalIgnoreCase))) return latest;

        // v1.0.0 and later: the release page holds a pointer to the build with the files.
        var pointer = latest.Assets.FirstOrDefault(a => a.Name.Equals("nightly-tag.txt", StringComparison.OrdinalIgnoreCase));
        if (pointer is not null)
        {
            var tag = (await Api.GetStringAsync(pointer.Url, ct)).Trim();
            if (Regex.IsMatch(tag, @"^b\d+$"))
            {
                Log?.Invoke($"Release {latest.Tag} points to build {tag}.");
                return await GetReleaseAsync($"https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/{tag}", ct);
            }
        }
        throw new InvalidOperationException("Couldn't find the engine downloads on GitHub. Please try again later.");
    }

    private static async Task<Release> GetReleaseAsync(string url, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await Api.GetStringAsync(url, ct));
        var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        var assets = new List<Asset>();
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            var dl = a.GetProperty("browser_download_url").GetString() ?? "";
            if (name.Length > 0 && IsTrusted(dl)) assets.Add(new(name, dl, a.GetProperty("size").GetInt64(), Sha256Of(a)));
        }
        return new(tag, assets);
    }

    /// <summary>A release file's "digest": "sha256:&lt;64 hex&gt;" as lowercase hex, or null when GitHub gave none.</summary>
    internal static string? Sha256Of(JsonElement asset) =>
        asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
        && d.GetString() is { } s && Regex.Match(s, @"^sha256:([0-9a-fA-F]{64})$") is { Success: true } m
            ? m.Groups[1].Value.ToLowerInvariant() : null;

    private static bool IsTrusted(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    // ── Install ─────────────────────────────────────────────────────────────

    /// <summary>Downloads and unpacks the engine; returns the path of llama-server.exe.</summary>
    public async Task<string> InstallAsync(CancellationToken ct)
    {
        var release = await ResolveReleaseAsync(ct);
        var variant = DetectVariant();
        Log?.Invoke($"This computer: {variant.Description}.");
        string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

        Asset? Pick(string kind) => release.Assets.FirstOrDefault(a =>
            a.Name.StartsWith("llama-", StringComparison.OrdinalIgnoreCase)
            && a.Name.Contains($"-bin-win-{kind}", StringComparison.OrdinalIgnoreCase)
            && a.Name.EndsWith($"-{arch}.zip", StringComparison.OrdinalIgnoreCase));

        var binary = Pick(variant.Kind);
        string label = variant.Label;
        if (binary is null && variant.Kind.StartsWith("cuda"))
        {
            binary = Pick("cuda");   // any CUDA build is still better than none
        }
        if (binary is null) { binary = Pick("vulkan"); label = "vulkan"; }
        if (binary is null) { binary = Pick("cpu"); label = "cpu"; }
        if (binary is null) throw new InvalidOperationException("This release has no Windows engine for this computer.");

        // CUDA builds need the matching CUDA runtime files beside them.
        Asset? runtime = null;
        var cudaVer = Regex.Match(binary.Name, @"cuda-(\d+\.\d+)");
        if (cudaVer.Success)
        {
            label = "cuda" + cudaVer.Groups[1].Value;
            runtime = release.Assets.FirstOrDefault(a => a.Name.StartsWith("cudart-", StringComparison.OrdinalIgnoreCase)
                && a.Name.Contains($"win-cuda-{cudaVer.Groups[1].Value}-{arch}", StringComparison.OrdinalIgnoreCase));
        }

        var finalDir = Path.Combine(EngineRoot, $"{release.Tag}-{label}");
        if (File.Exists(Path.Combine(finalDir, "llama-server.exe")))
        {
            Log?.Invoke($"The newest engine ({release.Tag}) is already installed.");
            return Path.Combine(finalDir, "llama-server.exe");
        }

        CleanStaleWork(Path.GetDirectoryName(finalDir)!);
        var work = $"{finalDir}.installing-{Environment.ProcessId}-{Guid.NewGuid():N}";   // its own: another install may be running
        Directory.CreateDirectory(work);
        try
        {
            if (runtime is not null) await DownloadAndExtractAsync(runtime, work, "graphics card runtime", ct);
            await DownloadAndExtractAsync(binary, work, "engine", ct);
            var exe = Directory.GetFiles(work, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new InvalidOperationException("The download didn't contain llama-server.exe.");
            if (Path.GetDirectoryName(exe) != work)
                throw new InvalidOperationException("Unexpected folder layout in the engine download.");
            if (Directory.Exists(finalDir)) Directory.Delete(finalDir, recursive: true);
            Directory.Move(work, finalDir);
            Log?.Invoke($"Installed {release.Tag} ({label}) in {finalDir}");
            return Path.Combine(finalDir, "llama-server.exe");
        }
        catch
        {
            try { Directory.Delete(work, recursive: true); } catch { }
            throw;
        }
    }

    // ── The picture engine (stable-diffusion.cpp's sd-server) ───────────────

    public static string PictureEngineRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "PictureEngine");

    /// <summary>"master-1127-79dc7ca-cuda12" → 1127.</summary>
    public static int PictureBuildNumber(string dir)
    {
        var m = Regex.Match(Path.GetFileName(dir), @"^master-(\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    /// <summary>The newest installed picture engine's sd-server.exe, or null.</summary>
    public static string? InstalledPictureEngine()
    {
        try
        {
            if (!Directory.Exists(PictureEngineRoot)) return null;
            return Directory.GetDirectories(PictureEngineRoot)
                .Where(d => !d.Contains(".installing", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(PictureBuildNumber).ThenBy(KindRank).ThenByDescending(Directory.GetLastWriteTimeUtc)
                .Select(d => Path.Combine(d, "sd-server.exe"))
                .FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    /// <summary>
    /// Installs the picture engine from stable-diffusion.cpp's official GitHub releases into
    /// %AppData%\TalkBuddy\PictureEngine\{tag}-{kind}. NVIDIA cards get the CUDA 12 build (built with
    /// kernels for every card from the GTX 10 series to the RTX 50 series) plus its runtime files;
    /// other graphics get Vulkan; otherwise plain CPU. Returns the path of sd-server.exe.
    /// </summary>
    public async Task<string> InstallPictureEngineAsync(CancellationToken ct)
    {
        Log?.Invoke("Asking GitHub for the newest stable-diffusion.cpp release…");
        var release = await GetReleaseAsync("https://api.github.com/repos/leejet/stable-diffusion.cpp/releases/latest", ct);
        var cuda = NvidiaCudaVersion();
        string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        Asset? Pick(string kind) => release.Assets.FirstOrDefault(a =>
            a.Name.StartsWith("sd-", StringComparison.OrdinalIgnoreCase)
            && a.Name.EndsWith($"-bin-win-{kind}-{arch}.zip", StringComparison.OrdinalIgnoreCase));

        // The CUDA 12.8 build runs on any driver that reports CUDA 12.8 or newer (13.x included).
        Asset? binary = null; string label = "";
        if (cuda is not null && cuda >= new Version(12, 8)) { binary = Pick("cuda12"); label = "cuda12"; }
        Log?.Invoke(binary is not null ? "This computer: NVIDIA graphics card (CUDA)." : "This computer: graphics card (Vulkan) or processor.");
        if (binary is null) { binary = Pick("vulkan"); label = "vulkan"; }
        if (binary is null) { binary = Pick("cpu"); label = "cpu"; }
        if (binary is null) throw new InvalidOperationException("This release has no Windows picture engine for this computer.");

        Asset? runtime = label == "cuda12"
            ? release.Assets.FirstOrDefault(a => a.Name.StartsWith("cudart-", StringComparison.OrdinalIgnoreCase)
                && a.Name.Contains("win-cu12", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith($"-{arch}.zip", StringComparison.OrdinalIgnoreCase))
            : null;

        var finalDir = Path.Combine(PictureEngineRoot, $"{release.Tag}-{label}");
        if (File.Exists(Path.Combine(finalDir, "sd-server.exe")))
        {
            Log?.Invoke($"The newest picture engine ({release.Tag}) is already installed.");
            return Path.Combine(finalDir, "sd-server.exe");
        }

        CleanStaleWork(Path.GetDirectoryName(finalDir)!);
        var work = $"{finalDir}.installing-{Environment.ProcessId}-{Guid.NewGuid():N}";   // its own: another install may be running
        Directory.CreateDirectory(work);
        try
        {
            if (runtime is not null) await DownloadAndExtractAsync(runtime, work, "graphics card runtime", ct, flatten: true);
            await DownloadAndExtractAsync(binary, work, "picture engine", ct, flatten: false);
            var exe = Directory.GetFiles(work, "sd-server.exe", SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new InvalidOperationException("The download didn't contain sd-server.exe.");
            // Some archives wrap everything in one folder: lift its contents up.
            var exeDir = Path.GetDirectoryName(exe)!;
            if (!string.Equals(exeDir, work, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var f in Directory.GetFiles(exeDir)) File.Move(f, Path.Combine(work, Path.GetFileName(f)), overwrite: true);
                foreach (var d in Directory.GetDirectories(exeDir))
                {
                    var target = Path.Combine(work, Path.GetFileName(d));
                    if (!Directory.Exists(target)) Directory.Move(d, target);
                }
            }
            if (Directory.Exists(finalDir)) Directory.Delete(finalDir, recursive: true);
            Directory.Move(work, finalDir);
            Log?.Invoke($"Installed the picture engine {release.Tag} ({label}) in {finalDir}");
            return Path.Combine(finalDir, "sd-server.exe");
        }
        catch
        {
            try { Directory.Delete(work, recursive: true); } catch { }
            throw;
        }
    }

    // ── NVIDIA's runtime for the classic engines ────────────────────────────

    /// <summary>
    /// TalkBuddy's own copy of NVIDIA's CUDA runtime (cudart, cuBLAS, cuBLASLt) in {12,13} subfolders, shared by
    /// every TalkBuddy on this PC. The classic engines (TalkBuddy's ClassicGpu) look here; without it they can only
    /// borrow the files from the installed engines, or run on the processor.
    /// </summary>
    public static string ClassicRuntimeRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "CudaRuntime");

    private static bool HasRuntimeFiles(string dir, int major) =>
        File.Exists(Path.Combine(dir, $"cudart64_{major}.dll"))
        && File.Exists(Path.Combine(dir, $"cublas64_{major}.dll"))
        && File.Exists(Path.Combine(dir, $"cublasLt64_{major}.dll"));

    public static bool HasClassicRuntime(int major) => HasRuntimeFiles(Path.Combine(ClassicRuntimeRoot, major.ToString()), major);

    /// <summary>The CUDA versions this PC's driver can run, newest first. Empty without an NVIDIA card.</summary>
    public static int[] ClassicRuntimeVersionsWanted()
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64) return [];
        var cuda = NvidiaCudaVersion();
        if (cuda is null || cuda.Major < 12) return [];
        return cuda.Major >= 13 ? [13, 12] : [12];
    }

    /// <summary>
    /// Downloads the runtime files the classic engines need. CUDA 12 comes from stable-diffusion.cpp's release
    /// (12.8, the version the classic picture engine was tested with; llama.cpp only ships 12.4, which is older
    /// than what the CUDA 12 builds expect), CUDA 13 from llama.cpp's (13.x, for RTX 50-series chat).
    /// NVIDIA allows apps to ship these three files.
    /// </summary>
    public async Task InstallClassicRuntimeAsync(CancellationToken ct)
    {
        var wanted = ClassicRuntimeVersionsWanted();
        if (wanted.Length == 0)
            throw new InvalidOperationException(
                "This computer has no NVIDIA graphics card with a CUDA 12 or newer driver, so the classic engines use Vulkan or the processor instead.");
        foreach (var major in wanted)
        {
            if (HasClassicRuntime(major)) { Log?.Invoke($"The CUDA {major} runtime is already here."); continue; }
            Asset? asset;
            if (major == 12)
            {
                Log?.Invoke("Asking GitHub for stable-diffusion.cpp's CUDA 12 runtime…");
                var release = await GetReleaseAsync("https://api.github.com/repos/leejet/stable-diffusion.cpp/releases/latest", ct);
                asset = release.Assets.FirstOrDefault(a => a.Name.StartsWith("cudart-", StringComparison.OrdinalIgnoreCase)
                    && a.Name.Contains("win-cu12", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith("-x64.zip", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                Log?.Invoke($"Asking GitHub for llama.cpp's CUDA {major} runtime…");
                var release = await ResolveReleaseAsync(ct);
                asset = release.Assets
                    .Where(a => a.Name.StartsWith("cudart-", StringComparison.OrdinalIgnoreCase)
                             && Regex.IsMatch(a.Name, $@"win-cuda-{major}\.\d+-x64\.zip$", RegexOptions.IgnoreCase))
                    .OrderByDescending(a => a.Name, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            }
            if (asset is null) { Log?.Invoke($"No CUDA {major} runtime in the current release; skipped."); continue; }

            var finalDir = Path.Combine(ClassicRuntimeRoot, major.ToString());
            CleanStaleWork(Path.GetDirectoryName(finalDir)!);
            var work = $"{finalDir}.installing-{Environment.ProcessId}-{Guid.NewGuid():N}";   // its own: another install may be running
            Directory.CreateDirectory(work);
            try
            {
                await DownloadAndExtractAsync(asset, work, $"CUDA {major} runtime", ct, flatten: true);
                if (!HasRuntimeFiles(work, major))
                    throw new InvalidOperationException($"The CUDA {major} download didn't contain the expected files.");
                if (Directory.Exists(finalDir)) Directory.Delete(finalDir, recursive: true);
                Directory.Move(work, finalDir);
                Log?.Invoke($"Installed the CUDA {major} runtime in {finalDir}");
            }
            catch
            {
                try { Directory.Delete(work, recursive: true); } catch { }
                throw;
            }
        }
    }

    /// <summary>Why a finished download can't be trusted ("is incomplete", "doesn't match..."), or null when it's fine.</summary>
    internal static string? DownloadProblem(long expectedSize, string? expectedSha256, long gotSize, string gotSha256)
    {
        if (expectedSize > 0 && gotSize != expectedSize) return "is incomplete";
        if (expectedSha256 is not null && !string.Equals(expectedSha256, gotSha256, StringComparison.OrdinalIgnoreCase))
            return "doesn't match the checksum GitHub published";
        return null;
    }

    private static string? DownloadProblem(Asset asset, long gotSize, string gotSha256) =>
        DownloadProblem(asset.Size, asset.Sha256, gotSize, gotSha256);

    private async Task DownloadAndExtractAsync(Asset asset, string dir, string what, CancellationToken ct, bool flatten = true)
    {
        Log?.Invoke($"Downloading the {what} ({asset.Size / 1_000_000.0:F0} MB)…");
        var zip = Path.Combine(dir, asset.Name + ".part");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
        {
            http.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy-Online");
            using var watch = new StallWatch(ct);   // a dropped connection fails after a minute instead of waiting forever
            using var resp = await watch.WaitAsync(t => http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, t), "GitHub");
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? asset.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zip);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);   // checked as it arrives, no second read
            var buf = new byte[1 << 16];
            long done = 0; int n; var last = DateTime.MinValue;
            while ((n = await watch.ReadAsync(src, buf, done)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                hash.AppendData(buf, 0, n);
                done += n;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 200 && total > 0)
                {
                    last = DateTime.UtcNow;
                    Progress?.Invoke((double)done / total);
                }
            }
            // Nothing is unpacked, let alone run, unless it is exactly the file GitHub lists.
            var problem = DownloadProblem(asset, done, Convert.ToHexStringLower(hash.GetHashAndReset()));
            if (problem is not null)
            {
                dst.Close();
                try { File.Delete(zip); } catch { }
                throw new InvalidOperationException($"The {what} download {problem}, so it wasn't installed. Please try again.");
            }
            Log?.Invoke(asset.Sha256 is null
                ? $"GitHub published no checksum for the {what}; it came straight from GitHub over a secure connection."
                : $"The {what} matches GitHub's checksum.");
        }
        Progress?.Invoke(1);
        Log?.Invoke($"Unpacking the {what}…");
        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(zip);
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                // Flatten (llama.cpp): every file goes straight into the engine folder. Otherwise keep the
                // archive's folders. Either way, never write outside the engine folder.
                var target = Path.GetFullPath(Path.Combine(dir, flatten ? entry.Name : entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }, ct);
        File.Delete(zip);
    }
}

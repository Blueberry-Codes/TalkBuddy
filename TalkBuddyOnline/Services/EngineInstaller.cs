using System.Diagnostics;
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

    /// <summary>The newest installed engine's llama-server.exe, or null.</summary>
    public static string? Installed()
    {
        try
        {
            if (!Directory.Exists(EngineRoot)) return null;
            return Directory.GetDirectories(EngineRoot)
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
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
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

    private sealed record Asset(string Name, string Url, long Size);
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
            if (name.Length > 0 && IsTrusted(dl)) assets.Add(new(name, dl, a.GetProperty("size").GetInt64()));
        }
        return new(tag, assets);
    }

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

        var work = finalDir + ".installing";
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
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

    private async Task DownloadAndExtractAsync(Asset asset, string dir, string what, CancellationToken ct)
    {
        Log?.Invoke($"Downloading the {what} ({asset.Size / 1_000_000.0:F0} MB)…");
        var zip = Path.Combine(dir, asset.Name + ".part");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
        {
            http.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy-Online");
            using var resp = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? asset.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zip);
            var buf = new byte[1 << 16];
            long done = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 200 && total > 0)
                {
                    last = DateTime.UtcNow;
                    Progress?.Invoke((double)done / total);
                }
            }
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
                // Flatten: every file goes straight into the engine folder (never outside it).
                var target = Path.GetFullPath(Path.Combine(dir, entry.Name));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                entry.ExtractToFile(target, overwrite: true);
            }
        }, ct);
        File.Delete(zip);
    }
}

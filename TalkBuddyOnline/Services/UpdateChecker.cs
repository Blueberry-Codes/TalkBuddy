using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Reads GitHub release metadata for the online helper's update screen. TalkBuddy itself never goes online.
/// </summary>
public static class UpdateChecker
{
    public const string Repo = "Blueberry-Codes/TalkBuddy";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";

    public sealed record Asset(string Name, string Url, long Size, string? Sha256)
    {
        public bool CanInstall => Size > 0 && Sha256 is { Length: 64 } && IsReleaseAssetUrl(Url, Name);
    }

    public sealed record Release(Version Version, string Tag, string PageUrl, DateTime Published,
        Asset? AppZip, Asset? ChatEngineZip, Asset? PictureEngineZip)
    {
        /// <summary>The standard app zip size, shown as the default update choice.</summary>
        public long DownloadBytes => AppZip?.Size ?? 0;
    }

    /// <summary>
    /// The version of the TalkBuddy beside this helper (they ship together), or the helper's own when it runs
    /// on its own (for example from a build folder).
    /// </summary>
    public static Version CurrentVersion()
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "TalkBuddy.exe");
            if (File.Exists(exe) && ParseVersion(FileVersionInfo.GetVersionInfo(exe).FileVersion) is { } v) return v;
        }
        catch { }
        var own = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0);
        return new Version(own.Major, own.Minor, Math.Max(own.Build, 0));
    }

    /// <summary>"0.92.0", "v0.93", "0.92.0.0" or "1.0.0-beta" → a three-part version; null when there are no digits.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"(\d+)(?:\.(\d+))?(?:\.(\d+))?");
        if (!m.Success) return null;
        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
        return new Version(Part(1), Part(2), Part(3));
    }

    /// <summary>The newest published release, or null when GitHub has none. Throws when GitHub can't be reached.</summary>
    public static async Task<Release?> LatestAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy-Online");
        http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        using var resp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return ParseLatestJson(await resp.Content.ReadAsStringAsync(ct));
    }

    internal static Release? ParseLatestJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (ParseVersion(tag) is not { } version) return null;
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        if (!IsOurPage(page)) page = ReleasesPage;
        var published = root.TryGetProperty("published_at", out var p) && p.TryGetDateTime(out var when) ? when : DateTime.MinValue;
        Asset? appZip = null;
        Asset? chatZip = null;
        Asset? pictureZip = null;
        if (root.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var expectedApp = $"TalkBuddy-v{version.ToString(3)}-win-x64.zip";
                var expectedChat = $"TalkBuddy-v{version.ToString(3)}-chat-engine.zip";
                var expectedPicture = $"TalkBuddy-v{version.ToString(3)}-picture-engine.zip";
                if (!name.Equals(expectedApp, StringComparison.OrdinalIgnoreCase)
                    && !name.Equals(expectedChat, StringComparison.OrdinalIgnoreCase)
                    && !name.Equals(expectedPicture, StringComparison.OrdinalIgnoreCase)) continue;
                if (!a.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) || bytes <= 0) continue;
                var url = a.TryGetProperty("browser_download_url", out var download) ? download.GetString() ?? "" : "";
                var digest = a.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                var sha = ParseSha256(digest);
                var asset = new Asset(name, url, bytes, sha);
                if (name.Equals(expectedApp, StringComparison.OrdinalIgnoreCase)) appZip = asset;
                else if (name.Equals(expectedChat, StringComparison.OrdinalIgnoreCase)) chatZip = asset;
                else pictureZip = asset;
            }
        return new Release(version, tag, page, published, appZip, chatZip, pictureZip);
    }

    internal static string? ParseSha256(string digest)
    {
        var value = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : "";
        return value.Length == 64 && value.All(Uri.IsHexDigit) ? value.ToLowerInvariant() : null;
    }

    private static bool IsReleaseAssetUrl(string url, string name) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && u.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase)
        && Uri.UnescapeDataString(u.AbsolutePath).EndsWith("/" + name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Only TalkBuddy's own GitHub pages are ever opened from the Updates card.</summary>
    public static bool IsOurPage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && u.AbsolutePath.StartsWith($"/{Repo}/", StringComparison.OrdinalIgnoreCase);
}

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
/// Asks GitHub for TalkBuddy's newest release: one small request, made only by this helper (TalkBuddy itself
/// never goes online). It only tells; it never downloads or installs anything.
/// </summary>
public static class UpdateChecker
{
    public const string Repo = "Blueberry-Codes/TalkBuddy";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";

    /// <summary>DownloadBytes is the standard app zip size, not the largest optional release asset.</summary>
    public sealed record Release(Version Version, string Tag, string PageUrl, DateTime Published, long DownloadBytes);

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
        long bytes = 0;
        if (root.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
                if (a.TryGetProperty("name", out var n) && (n.GetString() ?? "").EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)
                    && a.TryGetProperty("size", out var s))
                {
                    bytes = s.GetInt64();
                    break;
                }
        return new Release(version, tag, page, published, bytes);
    }

    /// <summary>Only TalkBuddy's own GitHub pages are ever opened from the Updates card.</summary>
    public static bool IsOurPage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && u.AbsolutePath.StartsWith($"/{Repo}/", StringComparison.OrdinalIgnoreCase);
}

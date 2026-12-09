using System.Text.RegularExpressions;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Checksums for model downloads. When a Hugging Face link redirects to its file servers, the redirect names
/// the file's SHA-256 in <c>X-Linked-ETag</c> (big files, stored with Git LFS or Xet); the downloader hashes
/// the file as it arrives and keeps it only when the two agree. Plain logic, so the checks can try it
/// (FeatureChecks compiles this file in).
/// </summary>
public static partial class DownloadCheck
{
    /// <summary>
    /// The SHA-256 (lowercase hex) a Hugging Face response names in <c>X-Linked-ETag</c>, or null when the
    /// response isn't from Hugging Face or names none (small files carry a Git hash there instead).
    /// </summary>
    public static string? HuggingFaceSha256(Uri from, IEnumerable<string>? linkedEtag)
    {
        if (linkedEtag is null || from.Scheme != Uri.UriSchemeHttps || !IsHuggingFace(from.Host)) return null;
        foreach (var value in linkedEtag)
            if (Sha256Etag().Match(value.Trim()) is { Success: true } m) return m.Groups[1].Value.ToLowerInvariant();
        return null;
    }

    private static bool IsHuggingFace(string host) =>
        host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase)
        || host.Equals("hf.co", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".hf.co", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?:W/)?""?([0-9a-fA-F]{64})""?$")]
    private static partial Regex Sha256Etag();
}

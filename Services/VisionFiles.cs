namespace TalkBuddy.Services;

/// <summary>
/// Finds a chat model's vision file (an "mmproj", the part that reads pictures) by what the files are, not their
/// names: the vision file must hand pictures over at the model's own word width (Qwable 9B: 4096 both), and when both
/// files say which model family they belong to, the families must agree. Looks beside the model, where vision files are
/// downloaded with it. No UI, no model loading: header reads only (cached by GgufReader).
/// </summary>
public static class VisionFiles
{
    private static readonly Dictionary<string, (DateTime Stamp, string? Found)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The vision file for <paramref name="modelPath"/>, or null when there isn't one.</summary>
    public static string? FindFor(string? modelPath)
    {
        if (string.IsNullOrEmpty(modelPath)) return null;
        try
        {
            var folder = Path.GetDirectoryName(modelPath);
            if (folder is null || !Directory.Exists(folder)) return null;
            var stamp = Directory.GetLastWriteTimeUtc(folder);   // a vision file added or removed changes the folder's time
            lock (_cache)
                if (_cache.TryGetValue(modelPath, out var hit) && hit.Stamp == stamp) return hit.Found;
            var found = Search(modelPath, folder);
            lock (_cache) _cache[modelPath] = (stamp, found);
            return found;
        }
        catch { return null; }
    }

    private static string? Search(string modelPath, string folder)
    {
        var model = GgufReader.Read(modelPath);
        if (model is null || model.EmbeddingLength <= 0 || model.IsVisionProjector) return null;
        var stem = Path.GetFileNameWithoutExtension(modelPath);
        string? best = null;
        int bestScore = -1;
        foreach (var file in Directory.EnumerateFiles(folder, "*.gguf"))
        {
            if (!ModelFolders.IsProjector(file)) continue;
            var vision = GgufReader.Read(file);
            if (vision is not { IsVisionProjector: true } || vision.ProjectionDim != model.EmbeddingLength) continue;
            if (Known(vision.BaseName) && Known(model.BaseName) && !Same(vision.BaseName, model.BaseName)) continue;
            int score = (Known(vision.Name) && Same(vision.Name, model.Name) ? 4 : 0)
                      + (Known(vision.BaseName) && Same(vision.BaseName, model.BaseName) ? 2 : 0)
                      + SharedStart(Path.GetFileNameWithoutExtension(file).Replace("mmproj", "", StringComparison.OrdinalIgnoreCase).Trim('-', '_', '.'), stem);
            if (score > bestScore) { best = file; bestScore = score; }
        }
        return best;

        static bool Known(string s) => !string.IsNullOrWhiteSpace(s);
        static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A small tie-breaker: how many leading characters two file names share (capped, so the insides decide first).</summary>
    private static int SharedStart(string a, string b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && char.ToLowerInvariant(a[n]) == char.ToLowerInvariant(b[n])) n++;
        return Math.Min(n, 30) / 10;
    }
}

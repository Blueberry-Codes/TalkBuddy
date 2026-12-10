namespace TalkBuddy.Services;

/// <summary>
/// Which build of an engine TalkBuddy runs. The packaged copy (<c>engine\</c> or <c>picture-engine\</c> beside
/// TalkBuddy.exe) and the online helper's installs (<c>%AppData%\TalkBuddy\Engine</c> or <c>PictureEngine</c>,
/// one folder per build) compete: the newest build wins, then the best kind (CUDA, Vulkan, ...), then the
/// packaged copy, then the newest folder. Before 1.1.0 the packaged copy always won, so "Check for newer" in
/// the helper installed an engine TalkBuddy never used.
/// <para>A packaged copy names its build in <c>build.txt</c> (package.ps1 writes it from 1.1.0 on). One without
/// it (the 1.0 package) counts as the oldest build, so an install the person asked the helper for wins; with
/// no install, it is still used, so an offline package keeps working.</para>
/// </summary>
public static class EngineChoice
{
    public const string MarkerFile = "build.txt";

    /// <summary>The build named in a packaged engine's <c>build.txt</c> (e.g. "b12359-cuda13.5"), or "".</summary>
    public static string PackagedName(string folder)
    {
        try
        {
            var path = Path.Combine(folder, MarkerFile);
            if (!File.Exists(path) || new FileInfo(path).Length > 1024) return "";
            var name = File.ReadLines(path).FirstOrDefault()?.Trim() ?? "";
            return name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? name : "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// Every candidate program, best first: <paramref name="packaged"/> and each build folder under
    /// <paramref name="installRoot"/> (skipping ones still unpacking), ranked first by <paramref name="tier"/>
    /// (how well the build runs on this computer, <see cref="EngineFit.Tier"/>: a newer build that can't use the
    /// graphics card must not win), then by the engine's own <paramref name="build"/> and <paramref name="kind"/>
    /// rules applied to the build name.
    /// </summary>
    public static IEnumerable<string> Ordered(string packaged, string installRoot, string exe,
        Func<string, int> build, Func<string, int> kind, Func<string, int>? tier = null)
    {
        var all = new List<(string Dir, string Name, bool Packaged)> { (packaged, PackagedName(packaged), true) };
        try
        {
            if (Directory.Exists(installRoot))
                foreach (var dir in Directory.GetDirectories(installRoot))
                    if (!dir.Contains(".installing", StringComparison.OrdinalIgnoreCase))   // still unpacking, or left by an interrupted install
                        all.Add((dir, Path.GetFileName(dir), false));
        }
        catch { }
        return all.OrderBy(c => tier?.Invoke(c.Name) ?? 0).ThenByDescending(c => build(c.Name)).ThenBy(c => kind(c.Name))
                  .ThenByDescending(c => c.Packaged).ThenByDescending(c => FolderTime(c.Dir))
                  .Select(c => Path.Combine(c.Dir, exe));
    }

    /// <summary>The build a found engine program belongs to, for people to read: its folder's name, the name in
    /// a packaged copy's build.txt, or "the one that came with TalkBuddy".</summary>
    public static string BuildName(string exe)
    {
        var dir = Path.GetDirectoryName(exe) ?? "";
        var appDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        if (!string.Equals(Path.GetDirectoryName(dir)?.TrimEnd('\\', '/'), appDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(dir);
        var name = PackagedName(dir);
        return name.Length > 0 ? name : "the one that came with TalkBuddy";
    }

    private static DateTime FolderTime(string dir)
    {
        try { return Directory.GetLastWriteTimeUtc(dir); } catch { return DateTime.MinValue; }
    }
}

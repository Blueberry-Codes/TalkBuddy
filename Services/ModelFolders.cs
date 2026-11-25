using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Where chat models live. The main folder (<see cref="AppSettings.ModelsFolder"/>) is where new
/// downloads go; <see cref="AppSettings.ExtraModelsFolders"/> are more places to look, so models
/// spread across drives all show up in one list. One scanner for every backend and window.
/// </summary>
public static class ModelFolders
{
    /// <summary>Every configured folder (main first), de-duplicated, whether or not it exists yet.</summary>
    public static IReadOnlyList<string> All(AppSettings s)
    {
        var list = new List<string>();
        void Add(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            string full;
            try { full = Path.GetFullPath(folder.Trim()); } catch { return; }
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!list.Contains(full, StringComparer.OrdinalIgnoreCase)) list.Add(full);
        }
        Add(s.ModelsFolder);
        foreach (var f in s.ExtraModelsFolders ?? []) Add(f);
        return list;
    }

    /// <summary>
    /// Helper files that sit next to models but can't be talked to: vision projectors ("mmproj") and
    /// speculative-decoding drafts (EAGLE heads, "-draft" files).
    /// </summary>
    public static bool IsProjector(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-mmproj", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".mmproj", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("eagle", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-eagle", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-draft", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>All chat model files (.gguf, top level of each folder), sorted by name.</summary>
    public static IReadOnlyList<string> FindModels(AppSettings s)
    {
        var files = new List<string>();
        foreach (var folder in All(s))
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                // A model split into parts ("name-00001-of-00003.gguf") is listed once, by its first part;
                // the engine finds the other parts by itself.
                files.AddRange(Directory.GetFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly)
                    .Where(f => !IsProjector(f) && (SplitInfo(f) is not { } sp || sp.Part == 1)));
            }
            catch { /* an unplugged drive or a folder we can't read just contributes nothing */ }
        }
        return files.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ── Models that come in several parts ───────────────────────────────────

    private static readonly Regex SplitName = new(@"^(?<stem>.+)-(?<part>\d{5})-of-(?<total>\d{5})\.gguf$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>For "name-00002-of-00003.gguf": ("name", 2, 3). Null for a one-file model.</summary>
    public static (string Stem, int Part, int Total)? SplitInfo(string path)
    {
        var m = SplitName.Match(Path.GetFileName(path));
        if (!m.Success) return null;
        int part = int.Parse(m.Groups["part"].Value), total = int.Parse(m.Groups["total"].Value);
        return part >= 1 && total >= 1 && part <= total ? (m.Groups["stem"].Value, part, total) : null;
    }

    /// <summary>The paths of every part of a split model (whether they exist or not), or just the file itself.</summary>
    public static IReadOnlyList<string> Parts(string path)
    {
        if (SplitInfo(path) is not { } sp) return [path];
        var dir = Path.GetDirectoryName(path) ?? "";
        return Enumerable.Range(1, sp.Total)
            .Select(i => Path.Combine(dir, $"{sp.Stem}-{i:00000}-of-{sp.Total:00000}.gguf")).ToList();
    }

    /// <summary>Parts of a split model that aren't on disk (empty when complete or a one-file model).</summary>
    public static IReadOnlyList<string> MissingParts(string path) => Parts(path).Where(p => !File.Exists(p)).ToList();

    /// <summary>A model's size on disk: all of its parts added up.</summary>
    public static long ModelSize(string path)
    {
        long total = 0;
        foreach (var part in Parts(path))
            try { if (File.Exists(part)) total += new FileInfo(part).Length; } catch { }
        return total;
    }

    /// <summary>The name to show: the file name without ".gguf", and without "-00001-of-00003" for split models.</summary>
    public static string DisplayName(string path) =>
        SplitInfo(path) is { } sp ? sp.Stem : Path.GetFileNameWithoutExtension(path);

    /// <summary>Throws a plain-English error when a split model is missing parts (call before loading).</summary>
    public static void EnsureComplete(string path)
    {
        var missing = MissingParts(path);
        if (missing.Count == 0) return;
        var sp = SplitInfo(path)!.Value;
        throw new InvalidOperationException(
            $"{sp.Stem} comes in {sp.Total} parts and {missing.Count} {(missing.Count == 1 ? "is" : "are")} missing " +
            $"({string.Join(", ", missing.Select(Path.GetFileName))}). Download every part into the same folder.");
    }

    /// <summary>Makes sure the main folder exists (the app's own default can simply be created).</summary>
    public static void EnsureMainFolder(AppSettings s)
    {
        try { if (!string.IsNullOrWhiteSpace(s.ModelsFolder)) Directory.CreateDirectory(s.ModelsFolder); }
        catch { /* e.g. a drive that isn't there; the scan just finds nothing */ }
    }

    /// <summary>
    /// Adds the folder holding <paramref name="modelPath"/> to the places TalkBuddy looks, unless
    /// it's already one of them. Returns true when the list changed.
    /// </summary>
    public static bool IncludeFolderOf(AppSettings s, string modelPath)
    {
        var folder = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(folder)) return false;
        if (All(s).Contains(Path.GetFullPath(folder).TrimEnd('\\', '/'), StringComparer.OrdinalIgnoreCase)) return false;
        s.ExtraModelsFolders ??= new();
        s.ExtraModelsFolders.Add(folder);
        return true;
    }
}

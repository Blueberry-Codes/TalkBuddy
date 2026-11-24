using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    /// <summary>Vision projector files sit next to models but aren't chat models themselves.</summary>
    public static bool IsProjector(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-mmproj", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".mmproj", StringComparison.OrdinalIgnoreCase);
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
                files.AddRange(Directory.GetFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly).Where(f => !IsProjector(f)));
            }
            catch { /* an unplugged drive or a folder we can't read just contributes nothing */ }
        }
        return files.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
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

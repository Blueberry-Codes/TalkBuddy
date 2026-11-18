using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TalkBuddyOnline.Models;

public class BrowserFavorite
{
    public string Title { get; set; } = "";
    public string Url   { get; set; } = "";
}

public static class BrowserFavoritesStore
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "browser_watchlist.json");

    public static List<BrowserFavorite> Load()
    {
        if (!File.Exists(FilePath)) return new List<BrowserFavorite>();
        try { return JsonSerializer.Deserialize<List<BrowserFavorite>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public static void Save(List<BrowserFavorite> items)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* favorites are non-critical; never crash the UI */ }
    }
}

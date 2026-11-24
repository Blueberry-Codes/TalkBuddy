using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TalkBuddyOnline.Models;

public class SharedSettings
{
    public string ModelsFolder       { get; set; } = "";
    public string ThemeName          { get; set; } = "Hearth";   // TalkBuddy's default theme
    public bool   OfflineMode        { get; set; } = false;

    // Read from TalkBuddy's settings — TalkBuddyOnline never writes these
    public string ImageModelsFolder  { get; set; } = "";
    public string TextEncodersFolder { get; set; } = "";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "settings.json");

    public static SharedSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                return WithDefaults(JsonSerializer.Deserialize<SharedSettings>(json) ?? new SharedSettings());
            }
        }
        catch { }
        return WithDefaults(new SharedSettings());
    }

    /// <summary>TalkBuddy's own models folder when none has been chosen yet (same default as TalkBuddy).</summary>
    public static string DefaultModelsFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Models");

    private static SharedSettings WithDefaults(SharedSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.ModelsFolder)) s.ModelsFolder = DefaultModelsFolder;
        try { Directory.CreateDirectory(s.ModelsFolder); } catch { }
        return s;
    }

    // Patch-writes only our own fields into the shared file without stomping TalkBuddy's data.
    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);

            JsonObject root;
            if (File.Exists(FilePath))
            {
                // Refuse to write if the existing file isn't a JSON object (null, array, corrupt):
                // overwriting it would wipe TalkBuddy's settings.
                if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject existing) return;
                root = existing;
            }
            else root = new JsonObject();

            root["ModelsFolder"] = ModelsFolder;
            root["ThemeName"]    = ThemeName;
            root["OfflineMode"]  = OfflineMode;

            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }
}

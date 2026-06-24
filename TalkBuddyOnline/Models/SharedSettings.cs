using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TalkBuddyOnline.Models;

public class SharedSettings
{
    public string ModelsFolder       { get; set; } = "";
    public string ThemeName          { get; set; } = "Dark";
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
                return JsonSerializer.Deserialize<SharedSettings>(json) ?? new SharedSettings();
            }
        }
        catch { }
        return new SharedSettings();
    }

    // Patch-writes only our own fields into the shared file without stomping TalkBuddy's data.
    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);

            JsonNode root = File.Exists(FilePath)
                ? JsonNode.Parse(File.ReadAllText(FilePath)) ?? new JsonObject()
                : new JsonObject();

            root["ModelsFolder"] = ModelsFolder;
            root["ThemeName"]    = ThemeName;
            root["OfflineMode"]  = OfflineMode;

            File.WriteAllText(FilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

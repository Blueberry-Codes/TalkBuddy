using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TalkBuddyOnline.Models;

public class SharedSettings
{
    public string ModelsFolder       { get; set; } = "";
    public string ThemeName          { get; set; } = "Hearth";   // TalkBuddy's default theme
    public bool   OfflineMode        { get; set; } = false;

    // Read from TalkBuddy's settings: TalkBuddyOnline never writes these
    public string ImageModelsFolder  { get; set; } = "";
    public string TextEncodersFolder { get; set; } = "";
    public string VaeModelsFolder    { get; set; } = "";
    public string VideoModelsFolder  { get; set; } = "";
    public string LoraModelsFolder   { get; set; } = "";   // styles (LoRA) for the Lightbox and the Video Studio
    public string UpscaleModelsFolder { get; set; } = "";  // upscalers for Make it bigger

    /// <summary>Where TalkBuddy's Lightbox looks for VAEs (its VAE folder, else the picture models folder).</summary>
    public string VaeFolder => !string.IsNullOrWhiteSpace(VaeModelsFolder) ? VaeModelsFolder : ImageModelsFolder;

    /// <summary>Where the Video Studio and Bring to life look for video models: its own folder, else "Video" next to the picture models.</summary>
    public string VideoFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(VideoModelsFolder)) return VideoModelsFolder;
            if (string.IsNullOrWhiteSpace(ImageModelsFolder)) return "";
            try { return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ImageModelsFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))!, "Video"); }
            catch { return ""; }
        }
    }

    /// <summary>
    /// Where TalkBuddy's "Make it bigger" looks for upscalers: its own folder, else "Upscale" next to the picture models,
    /// else TalkBuddy's own folder (the same rule as TalkBuddy's PictureUpscaler.Folder).
    /// </summary>
    public string UpscaleFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(UpscaleModelsFolder)) return UpscaleModelsFolder;
            if (!string.IsNullOrWhiteSpace(ImageModelsFolder))
            {
                try { return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ImageModelsFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))!, "Upscale"); }
                catch { }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Upscale");
        }
    }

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

            var tmp = $"{FilePath}.{Environment.ProcessId}.tmp";   // TalkBuddy writes this file too
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }
}

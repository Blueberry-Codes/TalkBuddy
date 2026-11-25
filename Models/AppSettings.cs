using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TalkBuddy.Models;

public class AppSettings
{
    // Backend
    public BackendType BackendType    { get; set; } = BackendType.LLamaSharp;
    public string OllamaUrl           { get; set; } = "http://localhost:11434";
    public string OllamaModel         { get; set; } = "";
    public string LlamaCppUrl         { get; set; } = "http://localhost:8080";
    public string LLamaSharpGgufPath  { get; set; } = "";
    public string LLamaSharpModelsDir { get; set; } = "";

    // Image generation (in-process via StableDiffusion.NET)
    public string ImageModelsFolder  { get; set; } = "";
    /// <summary>Video models (Wan...). Empty = a "Video" folder next to the picture models folder.</summary>
    public string VideoModelsFolder  { get; set; } = "";
    public string LastVideoModelName { get; set; } = "";
    public string VaeModelsFolder        { get; set; } = ""; // folder containing .safetensors VAE files
    public string LastVaeName            { get; set; } = ""; // filename of last selected VAE; empty = built-in
    public string LoraModelsFolder       { get; set; } = ""; // folder containing .safetensors LoRA files
    public List<LoraSelection> ActiveLoras { get; set; } = new();
    public string TextEncodersFolder     { get; set; } = ""; // CLIP-L, CLIP-G, T5-XXL for FLUX/SD3/Qwen/Z-Image
    public string LastClipLName          { get; set; } = "";
    public string LastClipGName          { get; set; } = "";
    public string LastT5xxlName          { get; set; } = "";
    public string LastLlmEncoderName     { get; set; } = ""; // LLM text encoder (Qwen3 for Z-Image, Qwen2.5-VL for Qwen-Image)
    public string ControlNetModelsFolder { get; set; } = ""; // folder containing ControlNet .safetensors models
    public string LastControlNetModelName { get; set; } = ""; // last selected CN model filename (empty = disabled)
    public string ImageGenBackend  { get; set; } = "Disabled";
    public string A1111Url         { get; set; } = "http://localhost:7860";
    public string ForgeUrl         { get; set; } = "http://localhost:7860";
    public string ComfyUiUrl       { get; set; } = "http://localhost:8188";
    public string ImageSampler      { get; set; } = "Euler a";
    public double ImageCfgScale     { get; set; } = 7.0;
    public int    ImageSeed         { get; set; } = -1;
    public int    ImageWidth        { get; set; } = 512;
    public int    ImageHeight       { get; set; } = 512;
    public int    ImageSteps        { get; set; } = 20;
    public bool   ImageKarras       { get; set; } = false;
    public bool   ImageHiresFix     { get; set; } = false;
    public float  ImageHiresScale   { get; set; } = 1.5f;
    public float  ImageHiresDenoising { get; set; } = 0.5f;
    public double ImageEditStrength { get; set; } = 0.55;   // Edit Photo "how much to change"
    public int    ImageEditLongSide { get; set; } = 768;    // Edit Photo output size (longer side, px)
    public string ImageEditTool     { get; set; } = "Whole"; // Edit Photo tool: "Whole" (img2img) / "Paint" (inpaint)
    public double ImageInpaintStrength { get; set; } = 0.85; // "Paint an Area" strength
    public bool   ImageInpaintFill  { get; set; } = true;    // fill painted area from surroundings first
    public int    ImageBrushSize    { get; set; } = 24;      // brush radius, screen px

    // LLamaSharp / local models
    /// <summary>The app's own models folder for new installs (created on first use).</summary>
    public static string DefaultModelsFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Models");

    public string ModelsFolder  { get; set; } = DefaultModelsFolder;   // main folder: new downloads go here
    /// <summary>More folders to look in for chat models (models spread across drives).</summary>
    public List<string> ExtraModelsFolders { get; set; } = new();
    /// <summary>True once the person has saved Settings (so TalkBuddy stops choosing the engine for them).</summary>
    public bool EngineChoiceMade { get; set; }
    public bool   GpuModeAuto   { get; set; } = true;    // true = pick best GPU strategy at load time
    public string GpuMode       { get; set; } = "GPU";   // "CPU", "Hybrid", "GPU" — used when GpuModeAuto is false
    public int    GpuLayers     { get; set; } = 20;       // used when GpuMode == "Hybrid"
    public uint   ContextSize   { get; set; } = 4096;
    public float  RepeatPenalty { get; set; } = 1.1f;    // 1.0 = off, higher = stronger

    // Prompt history with paired negative prompts (most-recent first, max 20)
    public List<PromptHistoryEntry> PromptHistory { get; set; } = new();
    // Legacy field — kept so existing settings.json files deserialise without error; migrated in Load()
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ImagePromptHistory { get; set; }

    // Generations auto-save folder (empty = %AppData%\TalkBuddy\Generations)
    public string GenerationsFolder { get; set; } = "";

    // Prompt library (user-saved named prompts)
    public List<PromptLibraryEntry> PromptLibrary { get; set; } = new();

    // Soul → model binding: soul Name → model Id (path for LLamaSharp, name for Ollama/llama.cpp)
    public Dictionary<string, string> SoulModelBindings { get; set; } = new();

    // Favorites (model IDs / soul names pinned to top of picker windows)
    public List<string> FavoriteImageModels { get; set; } = new();
    public List<string> FavoriteChatModels  { get; set; } = new();
    public List<string> FavoriteLoraFiles   { get; set; } = new();
    public List<string> FavoriteSouls       { get; set; } = new();

    // User-locked souls (cannot be deleted until unlocked)
    public List<string> LockedSouls { get; set; } = new();

    // UI state
    public string LastSoulName        { get; set; } = "TalkBuddy Default";
    public string LastModelPath       { get; set; } = "";
    public string LastImageModelName  { get; set; } = "";
    public bool   ShowWelcomeOnLaunch { get; set; } = true;
    public int    ChatFontSize        { get; set; } = 14;  // 12 = Small, 14 = Medium, 18 = Large
    public string ThemeName           { get; set; } = "Hearth"; // Hearth (default), Dark, Obsidian, Banana, Boujee, Cyberpunk, Opulent, HighContrast
    public bool   SimplifiedMode        { get; set; } = false;
    public bool   JournalOpen           { get; set; } = true;   // Hearth: full journal (true) or the slim dot rail (false)
    public bool   GentleAnimations      { get; set; } = true;   // breathing orb and fades; off = still, for motion sensitivity
    public bool   OfflineMode           { get; set; } = false;

    // Agent tools (Ollama / llama.cpp only)
    public string WorkspaceFolder             { get; set; } = "";
    public bool   ToolsEnabled                { get; set; } = false;
    public bool   RequireConfirmationOnWrite  { get; set; } = true;
    // "Auto" sizes the tool list to the active model (see ToolTiering); "Basic"/"Standard"/"Full" override it.
    public string ToolSetMode                 { get; set; } = "Auto";
    // false = ignore ToolSetMode entirely and expose every tool regardless of model size —
    // for users experimenting with tool calling who accept the extra risk.
    public bool   ToolTieringEnabled           { get; set; } = true;
    public bool   ImageStudioSimpleMode { get; set; } = false;
    public bool   ImageGenLowVram       { get; set; } = false;
    /// <summary>True = paint with the classic in-app engine even when the built-in picture engine is installed.</summary>
    public bool   ClassicPictureEngine  { get; set; } = false;
    /// <summary>/picture descriptions: "Off", "Soul" (the soul rewrites it in its own voice) or "Professional" (a neutral prompt writer).</summary>
    public string PictureEnhancement    { get; set; } = "Off";
    /// <summary>Pause the chat model while painting: "Auto" (when both don't fit, or Low VRAM is on), "Always" or "Never".</summary>
    public string PauseChatWhilePainting { get; set; } = "Auto";
    public double WindowWidth        { get; set; } = 1000;
    public double WindowHeight       { get; set; } = 720;
    // HasWindowPosition is the real "position was saved" flag — WindowX/Y can be
    // legitimately negative on monitors left of / above the primary. The old
    // WindowX >= 0 check is kept as a fallback for settings.json files written
    // before this flag existed.
    public bool   HasWindowPosition  { get; set; } = false;
    public int    WindowX            { get; set; } = -1;
    public int    WindowY            { get; set; } = -1;

    // ── Persistence ──────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "settings.json");

    // Created before native model load, deleted on success. If it exists at startup the
    // previous session hard-crashed during loading and auto-load should be skipped.
    public static string LoadFlagPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "model_load_in_progress.flag");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json, _jsonOpts) ?? new AppSettings();
                // Migrate old string-only history to paired entries
                if (s.PromptHistory.Count == 0 && s.ImagePromptHistory?.Count > 0)
                    s.PromptHistory = s.ImagePromptHistory
                        .Select(p => new PromptHistoryEntry { Prompt = p })
                        .ToList();
                return s;
            }
        }
        catch { /* corrupted settings — fall back to defaults */ }
        // A brand-new install uses the built-in engine when one is present (bundled or installed).
        var fresh = new AppSettings();
        if (!File.Exists(FilePath) && TalkBuddy.Services.EngineHost.FindServer() is not null)
            fresh.BackendType = BackendType.BuiltIn;
        return fresh;
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, _jsonOpts));
        File.Move(tmp, FilePath, overwrite: true);
    }

    // Re-reads settings.json into the current instance so stale in-memory values
    // are replaced without needing to restart the app (e.g. after TalkBuddyOnline runs).
    public void ReloadFromDisk()
    {
        try
        {
            var f = Load();
            BackendType           = f.BackendType;
            OllamaUrl             = f.OllamaUrl;
            OllamaModel           = f.OllamaModel;
            LlamaCppUrl           = f.LlamaCppUrl;
            LLamaSharpGgufPath    = f.LLamaSharpGgufPath;
            LLamaSharpModelsDir   = f.LLamaSharpModelsDir;
            ImageModelsFolder     = f.ImageModelsFolder;
            VideoModelsFolder     = f.VideoModelsFolder;
            LastVideoModelName    = f.LastVideoModelName;
            VaeModelsFolder       = f.VaeModelsFolder;
            LastVaeName           = f.LastVaeName;
            LoraModelsFolder      = f.LoraModelsFolder;
            ActiveLoras           = f.ActiveLoras;
            TextEncodersFolder    = f.TextEncodersFolder;
            LastClipLName              = f.LastClipLName;
            LastClipGName              = f.LastClipGName;
            LastT5xxlName              = f.LastT5xxlName;
            LastLlmEncoderName         = f.LastLlmEncoderName;
            ControlNetModelsFolder     = f.ControlNetModelsFolder;
            LastControlNetModelName    = f.LastControlNetModelName;
            ImageGenBackend       = f.ImageGenBackend;
            A1111Url              = f.A1111Url;
            ForgeUrl              = f.ForgeUrl;
            ComfyUiUrl            = f.ComfyUiUrl;
            ImageSampler          = f.ImageSampler;
            ImageCfgScale         = f.ImageCfgScale;
            ImageSeed             = f.ImageSeed;
            ImageWidth            = f.ImageWidth;
            ImageHeight           = f.ImageHeight;
            ImageSteps            = f.ImageSteps;
            ImageKarras           = f.ImageKarras;
            ImageHiresFix         = f.ImageHiresFix;
            ImageHiresScale       = f.ImageHiresScale;
            ImageHiresDenoising   = f.ImageHiresDenoising;
            ModelsFolder          = f.ModelsFolder;
            ExtraModelsFolders    = f.ExtraModelsFolders ?? new();
            EngineChoiceMade      = f.EngineChoiceMade;
            GpuModeAuto           = f.GpuModeAuto;
            GpuMode               = f.GpuMode;
            GpuLayers             = f.GpuLayers;
            ContextSize           = f.ContextSize;
            RepeatPenalty         = f.RepeatPenalty;
            PromptHistory         = f.PromptHistory?.Count > 0 ? f.PromptHistory
                                    : (f.ImagePromptHistory ?? new()).Select(p => new PromptHistoryEntry { Prompt = p }).ToList();
            GenerationsFolder     = f.GenerationsFolder;
            PromptLibrary         = f.PromptLibrary;
            SoulModelBindings     = f.SoulModelBindings;
            FavoriteImageModels   = f.FavoriteImageModels;
            FavoriteChatModels    = f.FavoriteChatModels;
            FavoriteLoraFiles     = f.FavoriteLoraFiles;
            FavoriteSouls         = f.FavoriteSouls;
            LockedSouls           = f.LockedSouls;
            LastSoulName          = f.LastSoulName;
            LastImageModelName    = f.LastImageModelName;
            LastModelPath         = f.LastModelPath;
            ShowWelcomeOnLaunch   = f.ShowWelcomeOnLaunch;
            ChatFontSize          = f.ChatFontSize;
            ThemeName             = f.ThemeName;
            SimplifiedMode               = f.SimplifiedMode;
            OfflineMode                  = f.OfflineMode;
            WorkspaceFolder              = f.WorkspaceFolder;
            ToolsEnabled                 = f.ToolsEnabled;
            RequireConfirmationOnWrite   = f.RequireConfirmationOnWrite;
            ToolSetMode                  = f.ToolSetMode;
            ToolTieringEnabled           = f.ToolTieringEnabled;
            ImageStudioSimpleMode        = f.ImageStudioSimpleMode;
            ImageGenLowVram       = f.ImageGenLowVram;
            ClassicPictureEngine  = f.ClassicPictureEngine;
            PictureEnhancement    = string.IsNullOrEmpty(f.PictureEnhancement) ? "Off" : f.PictureEnhancement;
            PauseChatWhilePainting = string.IsNullOrEmpty(f.PauseChatWhilePainting) ? "Auto" : f.PauseChatWhilePainting;
            WindowWidth           = f.WindowWidth;
            WindowHeight          = f.WindowHeight;
            HasWindowPosition     = f.HasWindowPosition;
            WindowX               = f.WindowX;
            WindowY               = f.WindowY;
        }
        catch { }
    }
}

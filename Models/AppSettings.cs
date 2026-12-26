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
    /// <summary>Upscalers for "Make it bigger" (ESRGAN). Empty = an "Upscale" folder next to the picture models folder.</summary>
    public string UpscaleModelsFolder { get; set; } = "";
    public string LastUpscalerName   { get; set; } = "";
    // Video Studio choices, kept between visits
    public string VideoMode          { get; set; } = "describe";   // describe / picture / firstlast / keep
    public string VideoShape         { get; set; } = "wide";
    public Dictionary<string, int> VideoShapeSizes { get; set; } = new();   // shape id → 0 small, 1 standard, 2 HD/large
    public int    VideoSeconds       { get; set; } = 3;
    public string VideoQuality       { get; set; } = "balanced";   // quick / balanced / best
    public string VideoNegativePrompt { get; set; } = "static, frozen, blurry, low quality, distorted, deformed, extra limbs, flickering";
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
    public string ImageEditTool     { get; set; } = "Whole"; // Lightbox tool: "Whole" (Restyle) / "Paint" (Erase) / "Describe" (Instruct) / "Enhance"
    public double ImageEnhanceDetail { get; set; } = 1.0;    // Enhance: RelayVSR's "detail", 0.1 (gentle) to 1 (all it adds)
    public int    ImageEnhanceFactor { get; set; } = 2;      // Enhance: twice or four times as big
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
    public string GpuMode       { get; set; } = "GPU";   // "CPU", "Hybrid", "GPU": used when GpuModeAuto is false
    public int    GpuLayers     { get; set; } = 20;       // used when GpuMode == "Hybrid"
    public uint   ContextSize   { get; set; } = 4096;
    /// <summary>Conversation memory picked per model from what fits on the card (ContextPlanner); ContextSize is used when off.</summary>
    public bool   ContextAuto   { get; set; } = true;
    public float  RepeatPenalty { get; set; } = 1.1f;    // 1.0 = off, higher = stronger

    // Prompt history with paired negative prompts (most-recent first, max 20)
    public List<PromptHistoryEntry> PromptHistory { get; set; } = new();
    // Legacy field: kept so existing settings.json files deserialise without error; migrated in Load()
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

    /// <summary>
    /// The prompt style the person chose for a picture model (file name to <see cref="Services.PromptStyle.Key"/>), when
    /// TalkBuddy's own guess (<see cref="Services.PromptStyles.Detect"/>) was wrong. No entry: TalkBuddy's guess.
    /// </summary>
    public Dictionary<string, string> PromptStyleChoices { get; set; } = new();
    public List<string> FavoriteChatModels  { get; set; } = new();
    public List<string> FavoriteLoraFiles   { get; set; } = new();
    public List<string> FavoriteSouls       { get; set; } = new();
    /// <summary>File names of the album's favorite pictures and clips (the Album window's stars).</summary>
    public List<string> AlbumFavorites      { get; set; } = new();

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
    /// <summary>Saved notes go with the newest message. Off: a chat leaves them out. The notes stay on disk either way.</summary>
    public bool   MemoryEnabled         { get; set; } = true;
    /// <summary>After a reply, offer a fact from the person's own words. Off until they turn it on. Nothing is saved until they accept it.</summary>
    public bool   MemorySuggest         { get; set; } = false;
    // The composer's "think" chip: a thinking model thinks before answering (true) or answers right away (false)
    public bool   ChatThinking          { get; set; } = true;
    // Asked in chat ("draw me a lighthouse"), a soul can paint with the picture model (the painting tool; /picture always works)
    public bool   SoulCanPaint          { get; set; } = true;

    // Agent tools (Ollama / llama.cpp only)
    public string WorkspaceFolder             { get; set; } = "";
    public bool   ToolsEnabled                { get; set; } = false;
    public bool   RequireConfirmationOnWrite  { get; set; } = true;
    // "Auto" sizes the tool list to the active model (see ToolTiering); "Basic"/"Standard"/"Full" override it.
    public string ToolSetMode                 { get; set; } = "Auto";
    // false = ignore ToolSetMode entirely and expose every tool regardless of model size,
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

    // ── Voice (Settings > Voice) ──
    /// <summary>The voice used when a soul doesn't name its own (a Kokoro voice id such as "af_heart").</summary>
    public string VoiceName { get; set; } = "af_heart";
    /// <summary>Speaking speed, 0.7 to 1.4.</summary>
    public float  VoiceSpeed { get; set; } = 1.0f;
    /// <summary>Speak every reply as it arrives.</summary>
    public bool   ReadRepliesAloud { get; set; } = false;
    /// <summary>After speaking into the microphone: false = put the words in the message box, true = send them.</summary>
    public bool   SendAfterSpeaking { get; set; } = false;
    // The microphone starts a hands-free conversation: send on a pause, read the reply aloud, listen again
    public bool   HandsFree { get; set; } = false;
    // Video Studio: LTX-2.3 clips come with their soundtrack (needs its sound VAE); off = silent clips
    public bool   VideoSound { get; set; } = true;
    // Video Studio's player: play a clip's sound (off = muted)
    public bool   VideoSoundPlays { get; set; } = true;
    /// <summary>The Whisper model file name to listen with; empty = the quickest one found.</summary>
    public string ListeningModelName { get; set; } = "";
    public double WindowWidth        { get; set; } = 1000;
    public double WindowHeight       { get; set; } = 720;
    // HasWindowPosition is the real "position was saved" flag: WindowX/Y can be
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
        if (File.Exists(FilePath))
        {
            if (ReadFile() is { } saved) return saved;
            // Damaged (or unreadable for longer than a moment): keep a copy before defaults are ever saved over it
            try { File.Copy(FilePath, $"{FilePath}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: false); } catch { }
            return new AppSettings();
        }
        // A brand-new install uses the built-in engine when one is present (bundled or installed).
        var fresh = new AppSettings();
        if (TalkBuddy.Services.EngineHost.FindServer() is not null) fresh.BackendType = BackendType.BuiltIn;
        return fresh;
    }

    /// <summary>
    /// The saved settings, or null when the file can't be read or understood. A moment's lock (the online helper or
    /// a virus scanner holding it) is waited out with a few quick tries.
    /// </summary>
    private static AppSettings? ReadFile()
    {
        string json;
        for (int attempt = 0; ; attempt++)
        {
            try { json = File.ReadAllText(FilePath); break; }
            catch (IOException) when (attempt < 5) { Thread.Sleep(60); }
            catch { return null; }
        }
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(json, _jsonOpts);
            if (s is null) return null;
            // Migrate old string-only history to paired entries
            if (s.PromptHistory.Count == 0 && s.ImagePromptHistory?.Count > 0)
                s.PromptHistory = s.ImagePromptHistory
                    .Select(p => new PromptHistoryEntry { Prompt = p })
                    .ToList();
            s.Normalize();
            return s;
        }
        catch { return null; }
    }

    /// <summary>
    /// Writes the settings: to a temporary file of this program's own (the online helper writes the same file), then a
    /// quick swap, tried again if another program holds the file a moment. Throws when it still can't be saved.
    /// </summary>
    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(dir);
        var tmp = $"{FilePath}.{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, _jsonOpts));
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, FilePath, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(80); }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
    }

    // Re-reads settings.json into the current instance so stale in-memory values
    // are replaced without needing to restart the app (e.g. after TalkBuddyOnline runs).
    // Every public setting is copied, so a new setting can't be forgotten here (a hand-written
    // copy once missed seven of them, including Gentle Animations and the photo-edit settings).
    public void ReloadFromDisk()
    {
        try
        {
            // Only a file that really reads: a damaged or busy one must not turn everything back to defaults
            if (!File.Exists(FilePath) || ReadFile() is not { } fresh) return;
            foreach (var p in SettingProperties) Assign(p, this, p.GetValue(fresh));
        }
        catch { }
    }

    /// <summary>
    /// Sets one setting. Lists and dictionaries are refilled in place, so windows holding them (the Souls window keeps
    /// the favourite and locked souls) keep seeing the live ones.
    /// </summary>
    private static void Assign(System.Reflection.PropertyInfo p, AppSettings target, object? value)
    {
        var current = p.GetValue(target);
        if (ReferenceEquals(current, value)) return;
        if (current is System.Collections.IList list && value is System.Collections.IList items
            && current.GetType() == value.GetType() && !list.IsReadOnly && !list.IsFixedSize)
        {
            list.Clear();
            foreach (var item in items) list.Add(item);
        }
        else if (current is System.Collections.IDictionary map && value is System.Collections.IDictionary entries
                 && current.GetType() == value.GetType() && !map.IsReadOnly)
        {
            map.Clear();
            foreach (System.Collections.DictionaryEntry e in entries) map[e.Key] = e.Value;
        }
        else p.SetValue(target, value);
    }

    /// <summary>Every setting's value as JSON text, to tell later which ones changed.</summary>
    public Dictionary<string, string> Snapshot()
    {
        var map = new Dictionary<string, string>();
        foreach (var p in SettingProperties)
        {
            try { map[p.Name] = JsonSerializer.Serialize(p.GetValue(this), p.PropertyType); }
            catch { map[p.Name] = ""; }
        }
        return map;
    }

    /// <summary>A shallow copy of every setting.</summary>
    public AppSettings Copy()
    {
        var copy = new AppSettings();
        foreach (var p in SettingProperties) p.SetValue(copy, p.GetValue(this));
        return copy;
    }

    /// <summary>
    /// For a window that stays open beside the app (Settings) and writes all its values on Save:
    /// puts back every setting the window left as it was when it opened, but that something else
    /// changed while it was open (the Tools pill, the model picker, the Lightbox). So Save only
    /// changes what the person actually changed in that window.
    /// </summary>
    public void KeepChangesMadeElsewhere(Dictionary<string, string> whenOpened, Dictionary<string, string> beforeSave, AppSettings valuesBeforeSave)
    {
        var now = Snapshot();
        foreach (var p in SettingProperties)
        {
            if (!whenOpened.TryGetValue(p.Name, out var opened) || !beforeSave.TryGetValue(p.Name, out var before)) continue;
            if (now[p.Name] == opened && before != opened)
                Assign(p, this, p.GetValue(valuesBeforeSave));
        }
    }

    private static readonly System.Reflection.PropertyInfo[] SettingProperties =
        typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanRead && p.SetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0)
            .ToArray();

    /// <summary>Fills gaps an older or hand-edited settings file can leave.</summary>
    private void Normalize()
    {
        ExtraModelsFolders ??= new();
        PromptStyleChoices ??= new();
        if (string.IsNullOrEmpty(PictureEnhancement)) PictureEnhancement = "Off";
        if (string.IsNullOrEmpty(PauseChatWhilePainting)) PauseChatWhilePainting = "Auto";
        if (string.IsNullOrEmpty(VoiceName)) VoiceName = "af_heart";
        if (VoiceSpeed is < 0.5f or > 2f) VoiceSpeed = 1.0f;
        ListeningModelName ??= "";
    }
}

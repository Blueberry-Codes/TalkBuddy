using System.IO;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

public class SoulManager
{
    private readonly List<SoulPreset> _souls = [];

    public IReadOnlyList<SoulPreset> Souls => _souls;
    public SoulPreset? Active { get; private set; }

    public void LoadFromDirectory(string soulsDir)
    {
        _souls.Clear();
        if (!Directory.Exists(soulsDir)) return;

        foreach (var file in Directory.GetFiles(soulsDir, "*.md"))
        {
            var preset = ParseSoulFile(file);
            if (preset is not null)
                _souls.Add(preset);
        }

        _souls.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
    }

    public SoulPreset? FindByName(string name)
        => _souls.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void SetActive(SoulPreset preset)
        => Active = preset;

    // Stems of the souls shipped in the repo's Souls/ folder. Treated as built-in (edits save as a copy).
    private static readonly HashSet<string> _builtInStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "default", "clyde", "gentle_guide", "miss-fae", "dungeon_gm",
        "code_buddy", "creative_writer", "blank_slate"
    };

    public static bool IsBuiltInStem(string stem) => _builtInStems.Contains(stem);

    // Quotes a frontmatter value. Escapes backslash and double quote, and flattens line breaks
    // (the parser is line based). Read back with Unquote.
    public static string Quote(string? value)
    {
        var v = (value ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        return "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    // Backward compatible: values quoted by older builds (no escapes) parse as before.
    private static string Unquote(string raw)
    {
        raw = raw.Trim();
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            var inner = raw[1..^1];
            if (inner.Contains('\\'))
            {
                var sb = new System.Text.StringBuilder(inner.Length);
                for (var i = 0; i < inner.Length; i++)
                {
                    if (inner[i] == '\\' && i + 1 < inner.Length && (inner[i + 1] == '"' || inner[i + 1] == '\\'))
                        sb.Append(inner[++i]);
                    else
                        sb.Append(inner[i]);
                }
                return sb.ToString();
            }
            return inner;
        }
        return raw.Trim('"');
    }

    // Single writer for soul files so every window escapes values the same way.
    // glow, voice and forge are optional extras (see SoulPreset.Glow / Voice / Forge); older readers ignore them.
    public static string BuildFileText(string name, string desc, string author, string version, string body,
                                       string? glow = null, IReadOnlyDictionary<string, string>? forge = null, string? voice = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"name: {Quote(name)}");
        if (!string.IsNullOrEmpty(desc))   sb.AppendLine($"description: {Quote(desc)}");
        if (!string.IsNullOrEmpty(author)) sb.AppendLine($"author: {Quote(author)}");
        sb.AppendLine($"version: {Quote(version)}");
        if (!string.IsNullOrEmpty(glow))   sb.AppendLine($"glow: {Quote(glow)}");
        if (!string.IsNullOrEmpty(voice))  sb.AppendLine($"voice: {Quote(voice)}");
        if (forge is not null)
            foreach (var (key, value) in forge)
                if (IsForgeKey(key) && !string.IsNullOrEmpty(value)) sb.AppendLine($"{ForgePrefix}{key}: {Quote(value)}");
        sb.AppendLine("---");
        sb.AppendLine(body);
        return sb.ToString();
    }

    private const string ForgePrefix = "forge_";

    // Recipe keys are written as frontmatter keys, so keep them to plain identifiers.
    private static bool IsForgeKey(string key)
        => key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static SoulPreset? ParseSoulFile(string path)
    {
        try { return ParseText(File.ReadAllText(path), path); }
        catch { return null; }
    }

    // The one parser used by the loader, Soul Manager import, and Forge preview.
    // Returns null if the text is not a valid soul file.
    public static SoulPreset? ParseText(string text, string path = "")
    {
        try
        {
            if (!text.StartsWith("---")) return null;

            // Find closing ---
            var end = text.IndexOf("\n---", 3);
            if (end < 0) return null;

            var frontmatter = text[3..end].Trim();
            var body = text[(end + 4)..].TrimStart('\r', '\n');

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in frontmatter.Split('\n'))
            {
                var colon = line.IndexOf(':');
                if (colon < 0) continue;
                var key = line[..colon].Trim();
                fields[key] = Unquote(line[(colon + 1)..]);
            }

            var forge = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in fields)
                if (key.StartsWith(ForgePrefix, StringComparison.OrdinalIgnoreCase) && key.Length > ForgePrefix.Length)
                    forge[key[ForgePrefix.Length..]] = value;

            return new SoulPreset
            {
                Name         = fields.GetValueOrDefault("name", Path.GetFileNameWithoutExtension(path)),
                Description  = fields.GetValueOrDefault("description", ""),
                Author       = fields.GetValueOrDefault("author", ""),
                Version      = fields.GetValueOrDefault("version", "1.0"),
                SystemPrompt = body,
                FilePath     = path,
                Glow         = fields.GetValueOrDefault("glow", ""),
                Voice        = fields.GetValueOrDefault("voice", ""),
                Forge        = forge
            };
        }
        catch { return null; }
    }
}

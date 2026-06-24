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

    private static SoulPreset? ParseSoulFile(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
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
                var val = line[(colon + 1)..].Trim().Trim('"');
                fields[key] = val;
            }

            return new SoulPreset
            {
                Name         = fields.GetValueOrDefault("name", Path.GetFileNameWithoutExtension(path)),
                Description  = fields.GetValueOrDefault("description", ""),
                Author       = fields.GetValueOrDefault("author", ""),
                Version      = fields.GetValueOrDefault("version", "1.0"),
                SystemPrompt = body,
                FilePath     = path
            };
        }
        catch { return null; }
    }
}

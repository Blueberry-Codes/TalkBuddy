using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace TalkBuddy.Services;

/// <summary>The three colours that make up a soul's presence orb (light core, warm edge, deep rim).</summary>
public sealed record OrbColors(Color Core, Color Edge, Color Deep)
{
    public IBrush EdgeBrush => new SolidColorBrush(Edge);
}

/// <summary>
/// Each soul glows in its own colour (Hearth design): the presence orb, the send button,
/// and the dots in the journal rail all use it, so you can tell personalities apart at a glance.
/// Built-in souls have fixed colours; any other soul gets a stable colour from its name.
/// </summary>
public static class SoulColors
{
    public static readonly OrbColors Amber  = new(Color.Parse("#FFE2B5"), Color.Parse("#FF9F45"), Color.Parse("#8A3D12"));
    public static readonly OrbColors Violet = new(Color.Parse("#EDE4FF"), Color.Parse("#8B6CFF"), Color.Parse("#2E1C78"));
    public static readonly OrbColors Sage   = new(Color.Parse("#E3F7EA"), Color.Parse("#4FB07A"), Color.Parse("#154A2E"));
    public static readonly OrbColors Teal   = new(Color.Parse("#D8FBF7"), Color.Parse("#2CC4B5"), Color.Parse("#0B4A45"));
    public static readonly OrbColors Rose   = new(Color.Parse("#FFE1EC"), Color.Parse("#E8679A"), Color.Parse("#5A1636"));
    public static readonly OrbColors Ember  = new(Color.Parse("#FFD9CF"), Color.Parse("#E5533D"), Color.Parse("#5A140A"));
    public static readonly OrbColors Sky    = new(Color.Parse("#DDEEFF"), Color.Parse("#4A90E2"), Color.Parse("#0E2C55"));
    public static readonly OrbColors Gold   = new(Color.Parse("#FFF1C2"), Color.Parse("#D4A818"), Color.Parse("#4A3606"));

    private static readonly OrbColors[] Palette = [Amber, Violet, Sage, Teal, Rose, Ember, Sky, Gold];

    /// <summary>The glows a soul can wear, by the name stored in its <c>glow:</c> frontmatter.</summary>
    public static readonly IReadOnlyList<(string Name, OrbColors Colors)> Choices =
    [
        ("Amber", Amber), ("Violet", Violet), ("Sage", Sage), ("Teal", Teal),
        ("Rose", Rose), ("Ember", Ember), ("Sky", Sky), ("Gold", Gold),
    ];

    // Souls that picked their own glow (soul name -> colours). Replaced whenever the soul list loads.
    private static Dictionary<string, OrbColors> _chosen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Colours for a glow name, or null when the name isn't one of <see cref="Choices"/>.</summary>
    public static OrbColors? ByGlowName(string? glow)
    {
        foreach (var (name, colors) in Choices)
            if (name.Equals(glow?.Trim(), StringComparison.OrdinalIgnoreCase)) return colors;
        return null;
    }

    /// <summary>The glow name the soul would get on its own (built-in colour or one picked from its name).</summary>
    public static string DefaultGlowName(string? soulName)
    {
        var auto = Automatic(soulName);
        foreach (var (name, colors) in Choices)
            if (ReferenceEquals(colors, auto)) return name;
        return "Amber";
    }

    /// <summary>Remembers each soul's chosen glow so the header, journal and pickers all agree.</summary>
    public static void UseSoulGlows(IEnumerable<TalkBuddy.Models.SoulPreset> souls)
    {
        var map = new Dictionary<string, OrbColors>(StringComparer.OrdinalIgnoreCase);
        foreach (var soul in souls)
            if (ByGlowName(soul.Glow) is { } c && !string.IsNullOrWhiteSpace(soul.Name)) map[soul.Name.Trim()] = c;
        _chosen = map;
    }

    /// <summary>Colours for a soul, honouring its own <c>glow:</c> choice before the soul list is loaded too.</summary>
    public static OrbColors For(TalkBuddy.Models.SoulPreset soul) => ByGlowName(soul.Glow) ?? For(soul.Name);

    private static readonly Dictionary<string, OrbColors> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TalkBuddy Default"] = Amber,
        ["TalkBuddy"]         = Amber,
        ["Creative Writer"]   = Violet,
        ["Gentle Guide"]      = Sage,
        ["Code Buddy"]        = Teal,
        ["Miss Fae"]          = Rose,
        ["Dungeon GM"]        = Ember,
        ["Clyde"]             = Sky,
        ["Blank Slate"]       = Gold,
    };

    public static OrbColors For(string? soulName)
    {
        if (!string.IsNullOrWhiteSpace(soulName) && _chosen.TryGetValue(soulName.Trim(), out var chosen)) return chosen;
        return Automatic(soulName);
    }

    private static OrbColors Automatic(string? soulName)
    {
        if (string.IsNullOrWhiteSpace(soulName)) return Amber;
        if (BuiltIn.TryGetValue(soulName.Trim(), out var c)) return c;
        // Stable across runs (string.GetHashCode is randomised per process).
        int h = 17;
        foreach (var ch in soulName.Trim().ToLowerInvariant()) h = unchecked(h * 31 + ch);
        return Palette[(int)((uint)h % (uint)Palette.Length)];
    }
}

namespace TalkBuddy.Models;

public class SoulPreset
{
    public string Name         { get; init; } = "";
    public string Description  { get; init; } = "";
    public string Author       { get; init; } = "";
    public string Version      { get; init; } = "1.0";
    public string SystemPrompt { get; init; } = "";
    public string FilePath     { get; init; } = "";

    /// <summary>Glow colour name from <c>glow:</c> in the frontmatter (Amber, Violet, ...); empty = automatic.</summary>
    public string Glow         { get; init; } = "";
    /// <summary>Speaking voice from <c>voice:</c> in the frontmatter (a Kokoro voice id); empty = Settings' voice.</summary>
    public string Voice        { get; init; } = "";

    /// <summary>
    /// The Soul Forge recipe this soul was made from (<c>forge_*</c> frontmatter keys, key without the
    /// prefix), so the Souls window can show and re-roll its personality. Empty for hand-written souls.
    /// </summary>
    public IReadOnlyDictionary<string, string> Forge { get; init; } = new Dictionary<string, string>();

    public override string ToString() => Name;
}

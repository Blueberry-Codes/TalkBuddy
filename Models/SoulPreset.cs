namespace TalkBuddy.Models;

public class SoulPreset
{
    public string Name         { get; init; } = "";
    public string Description  { get; init; } = "";
    public string Author       { get; init; } = "";
    public string Version      { get; init; } = "1.0";
    public string SystemPrompt { get; init; } = "";
    public string FilePath     { get; init; } = "";

    public override string ToString() => Name;
}

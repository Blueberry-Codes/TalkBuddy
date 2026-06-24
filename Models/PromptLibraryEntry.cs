namespace TalkBuddy.Models;

public class PromptLibraryEntry
{
    public string Name           { get; set; } = "";
    public string Prompt         { get; set; } = "";
    public string NegativePrompt { get; set; } = "";
    public bool   IsFavorite     { get; set; } = false;
}

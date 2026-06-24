namespace TalkBuddy.Models;

public class PromptHistoryEntry
{
    public string Prompt         { get; set; } = "";
    public string NegativePrompt { get; set; } = "";

    // Used by PromptHistoryWindow DataTemplate bindings
    public bool   HasNeg  => !string.IsNullOrEmpty(NegativePrompt);
    public string NegStr  => string.IsNullOrEmpty(NegativePrompt) ? "" : $"— {NegativePrompt}";
}

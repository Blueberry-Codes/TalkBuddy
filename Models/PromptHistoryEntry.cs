using System.Text.Json.Serialization;

namespace TalkBuddy.Models;

public class PromptHistoryEntry
{
    public string Prompt         { get; set; } = "";
    public string NegativePrompt { get; set; } = "";

    // Used by PromptHistoryWindow DataTemplate bindings (display only, not saved)
    [JsonIgnore] public bool   HasNeg => !string.IsNullOrEmpty(NegativePrompt);
    [JsonIgnore] public string NegStr => string.IsNullOrEmpty(NegativePrompt) ? "" : $"Avoid: {NegativePrompt}";
}

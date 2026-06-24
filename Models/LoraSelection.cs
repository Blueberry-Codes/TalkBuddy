namespace TalkBuddy.Models;

public class LoraSelection
{
    public string FileName   { get; set; } = ""; // filename only (relative to LoraModelsFolder)
    public float  Multiplier { get; set; } = 1.0f;
}

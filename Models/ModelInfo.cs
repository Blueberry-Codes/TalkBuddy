namespace TalkBuddy.Models;

public record ModelInfo(string Id, string DisplayName, string SizeLabel, BackendType Backend, long SizeBytes = 0)
{
    public override string ToString() => DisplayName;
}

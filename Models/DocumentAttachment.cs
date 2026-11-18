using System.Text.Json.Serialization;

namespace TalkBuddy.Models;

public sealed class DocumentAttachment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = "";
    public string Text { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public bool IsTruncated { get; set; }

    [JsonIgnore]
    public string Description => IsTruncated
        ? $"First {Text.Length:N0} characters included"
        : $"{Text.Length:N0} characters included";
}

using System.Text.Json.Serialization;

namespace TalkBuddy.Models;

public enum MessageRole { System, User, Assistant }

// [JsonConstructor] on the primary constructor is REQUIRED: this record has two
// public constructors, and System.Text.Json refuses to deserialize a type with
// multiple parameterized constructors unless one is explicitly marked. Without it,
// every ConversationMessage deserialize throws, which makes the whole
// ConversationRecord fail to load: silently swallowed by ConversationStore.LoadAll's
// per-file catch, so LoadAll returns 0 records and no saved chat can be reopened.
[method: JsonConstructor]
public record ConversationMessage(
    MessageRole Role,
    string Content,
    DateTime Timestamp)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Failure { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsStopped { get; init; }
    /// <summary>A picture painted in the chat (/picture): the saved PNG next to the Lightbox's pictures.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImagePath { get; init; }
    /// <summary>Pictures the person showed the model with this message (TalkBuddy's own copies, see ChatPictures).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Pictures { get; init; }

    public ConversationMessage(MessageRole role, string content)
        : this(role, content, DateTime.Now) { }
}

namespace TalkBuddy.Models;

public class ConversationRecord
{
    public string   Id        { get; set; } = Guid.NewGuid().ToString("N");
    public string   Title     { get; set; } = "New Conversation";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string   ModelName { get; set; } = "";
    public string   SoulName  { get; set; } = "";

    public List<ConversationMessage> Messages { get; set; } = [];
    public List<DocumentAttachment> Attachments { get; set; } = [];
}

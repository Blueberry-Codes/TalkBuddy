using TalkBuddy.Models;

namespace TalkBuddy.Services;

public class ChatService
{
    private readonly List<ConversationMessage> _history = [];
    private string _systemPrompt = "";

    public IReadOnlyList<ConversationMessage> GetHistory() => _history;

    public void SetSystemPrompt(string prompt)
    {
        _systemPrompt = prompt;
        // Replace the system message in place so switching souls doesn't wipe the conversation.
        // ClearHistory() is still available for explicit "New conversation" actions.
        if (_history.Count > 0 && _history[0].Role == MessageRole.System)
            _history[0] = new ConversationMessage(MessageRole.System, prompt);
        else if (!string.IsNullOrWhiteSpace(prompt))
            _history.Insert(0, new ConversationMessage(MessageRole.System, prompt));
    }

    public void ClearHistory()
    {
        _history.Clear();
        if (!string.IsNullOrWhiteSpace(_systemPrompt))
            _history.Add(new ConversationMessage(MessageRole.System, _systemPrompt));
    }

    public void AddUserMessage(string content, IReadOnlyList<string>? pictures = null)
        => _history.Add(new ConversationMessage(MessageRole.User, content) { Pictures = pictures is { Count: > 0 } ? pictures : null });

    public void AddAssistantMessage(string content, bool stopped = false, string? failure = null)
        => _history.Add(new ConversationMessage(MessageRole.Assistant, content) { IsStopped = stopped, Failure = failure });

    /// <summary>A picture painted in the chat. Its text (the description) is what the model later sees.</summary>
    public void AddPictureMessage(string content, string imagePath)
        => _history.Add(new ConversationMessage(MessageRole.Assistant, content) { ImagePath = imagePath });

    public IReadOnlyList<ConversationMessage> GetInferenceHistory()
    {
        var messages = new List<ConversationMessage>();
        for (int i = 0; i < _history.Count; i++)
        {
            var message = _history[i];
            if (message.Failure is not null && string.IsNullOrWhiteSpace(message.Content))
            {
                // Keep the question as context, but do not turn a UI failure notice into an answer.
                continue;
            }
            if (message.Role == MessageRole.User && i + 1 < _history.Count && IsStoppedWithoutReply(_history[i + 1]))
            {
                // The user deliberately stopped this question before any reply. Unlike a failure,
                // it must not be carried into (merged with) their next message.
                continue;
            }
            var clean = message.Failure is null ? message : message with { Failure = null };
            if (clean.Role == MessageRole.User && messages.Count > 0 && messages[^1].Role == MessageRole.User)
                messages[^1] = clean with
                {
                    // A message can be only pictures, with no words
                    Content = string.Join("\n\n", new[] { messages[^1].Content, clean.Content }.Where(c => c.Length > 0)),
                    Pictures = Join(messages[^1].Pictures, clean.Pictures),
                };
            // A reply followed by the picture the soul painted: one turn for the model (many chat templates refuse two
            // replies in a row)
            else if (clean.Role == MessageRole.Assistant && messages.Count > 0 && messages[^1].Role == MessageRole.Assistant)
                messages[^1] = messages[^1] with
                {
                    Content = string.Join("\n\n", new[] { messages[^1].Content, clean.Content }.Where(c => c.Length > 0)),
                    ImagePath = clean.ImagePath ?? messages[^1].ImagePath,
                };
            else messages.Add(clean);
        }
        return messages;

        static IReadOnlyList<string>? Join(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
            a is not { Count: > 0 } ? b : b is not { Count: > 0 } ? a : [.. a, .. b];

        static bool IsStoppedWithoutReply(ConversationMessage m) =>
            m.Role == MessageRole.Assistant && m.IsStopped && string.IsNullOrWhiteSpace(m.Content);
    }

    /// <summary>The newest message from the person (its pictures go with it when it's retried or edited).</summary>
    public ConversationMessage? LastUserMessage => _history.LastOrDefault(m => m.Role == MessageRole.User);

    public string? RemoveLastExchange()
    {
        // Remove the last user message AND everything after it (the assistant reply,
        // tool results). The caller re-sends the returned text, which re-adds the user
        // message: removing only the assistant reply would duplicate the user turn.
        var lastUser = _history.FindLastIndex(m => m.Role == MessageRole.User);
        if (lastUser < 0) return null;
        var text = _history[lastUser].Content;
        _history.RemoveRange(lastUser, _history.Count - lastUser);
        return text;
    }

    public void LoadHistory(IEnumerable<ConversationMessage> messages)
    {
        _history.Clear();
        _history.AddRange(messages);
        var sys = _history.FirstOrDefault(m => m.Role == MessageRole.System);
        if (sys is not null) _systemPrompt = sys.Content;
    }
}

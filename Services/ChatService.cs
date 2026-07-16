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

    public void AddUserMessage(string content)
        => _history.Add(new ConversationMessage(MessageRole.User, content));

    public void AddAssistantMessage(string content)
        => _history.Add(new ConversationMessage(MessageRole.Assistant, content));

    public string? RemoveLastExchange()
    {
        // Remove the last user message AND everything after it (the assistant reply,
        // tool results). The caller re-sends the returned text, which re-adds the user
        // message — removing only the assistant reply would duplicate the user turn.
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

using TalkBuddy.Models;

namespace TalkBuddy.Backends;

public interface ILLMBackend
{
    event Action<string>? OnToken;
    event Action<string>? OnError;
    event Action<string>? OnComplete;        // string = final cleaned response text
    event Action<string>? OnThinkingComplete; // string = raw think-block content (may never fire)

    bool SupportsModelListing  { get; }
    bool SupportsToolCalling   { get; }

    Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken ct);
    Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct);
}

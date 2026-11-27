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

    /// <summary>
    /// A short side job (a picture or video description) where a thinking model's private reasoning only costs time:
    /// measured on the RTX 5070, a 50-word description took 0.8 s without it and 47 s with it (3,805 tokens). Backends
    /// that can switch thinking off for one request do; the rest send it as usual.
    /// </summary>
    Task SendWithoutThinkingAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendAsync(history, ct);
}

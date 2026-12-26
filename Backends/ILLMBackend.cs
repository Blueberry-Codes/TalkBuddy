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
    /// One request without a thinking model's private reasoning first: picture and video descriptions (measured on the
    /// RTX 5070, a 50-word description took 0.8 s without it and 47 s with it, 3,805 tokens), and chat replies when the
    /// person switches "think" off. Backends that can switch thinking off for one request do (<see cref="CanSkipThinking"/>);
    /// the rest send it as usual.
    /// </summary>
    Task SendWithoutThinkingAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendAsync(history, ct);

    /// <summary>True when <see cref="SendWithoutThinkingAsync"/> really asks the model not to think (chat's "think" chip shows then).</summary>
    bool CanSkipThinking => false;

    /// <summary>
    /// Whether the loaded model can be shown pictures (messages' <see cref="ConversationMessage.Pictures"/>): the built-in
    /// engine when the model's vision file sits beside it, a server when it says the model can see. Never throws.
    /// </summary>
    Task<bool> CanSeePicturesAsync(CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// The model file a picture reader (mmproj) would go beside, for an engine that sees through one kept next to the
    /// model (the built-in engine); null for the rest. Lets TalkBuddy offer to fetch a missing reader.
    /// </summary>
    string? ModelFileForPictures => null;

    /// <summary>
    /// Whether the loaded model can be offered a tool (its chat template knows tools, or the server says so): the painting
    /// tool is offered only then, so models without tool support never see a tool list. Never throws.
    /// </summary>
    Task<bool> TakesToolsAsync(CancellationToken ct) => Task.FromResult(false);

    /// <summary>Gets the model ready to look at pictures before a turn that has some (the built-in engine starts its vision file once).</summary>
    Task PrepareForPicturesAsync(Action<string>? status, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// A short fact list for a message the short reader missed. The built-in engine sends it as one more turn on
    /// <paramref name="history"/>, so the cached conversation stays. Other backends do nothing. Cancellation returns
    /// without a list. Never reports through the chat events.
    /// </summary>
    Task<string?> PullFactsAsync(IReadOnlyList<ConversationMessage> history, string instruction, CancellationToken ct)
        => Task.FromResult<string?>(null);
}

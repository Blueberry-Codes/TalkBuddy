// JsonPatch is how the OpenAI SDK sends and reads fields it doesn't model. The SDK marks it as "for evaluation";
// it's pinned with OpenAI 2.15.0 and its use is kept to this file.
#pragma warning disable SCME0001

using System.ClientModel;
using System.Runtime.CompilerServices;
using OpenAI.Chat;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Backends;

/// <summary>
/// Shared by everything that talks to a local chat server through the OpenAI SDK (Ollama, a llama.cpp server, and the
/// built-in engine when tools are on): asking for a reply without the model's private thinking first, and reading the
/// thinking a server streams beside the answer (the SDK drops it). Tried against llama-server b12359 on 2026-11-28:
/// thinking off answered in 1.3 s where thinking took 15 s, and the thinking text came through.
/// </summary>
public static class OpenAICompat
{
    /// <summary>
    /// Asks the server to skip thinking for this request. A llama.cpp server (and the built-in engine): the chat template's
    /// enable_thinking switch plus a thinking budget of 0 (gpt-oss ignores the first and obeys the second). Never
    /// reasoning_effort there: Qwen3.8's template raises an error on a level it doesn't know. Ollama: reasoning_effort
    /// "none", which Ollama turns into thinking off for each model (its OpenAI page: gpt-oss can't stop, and gets "low").
    /// </summary>
    public static void SkipThinking(ChatCompletionOptions options, BackendType server)
    {
        if (server == BackendType.Ollama)
        {
            options.Patch.Set("$.reasoning_effort"u8, "none");
            return;
        }
        options.Patch.Set("$.chat_template_kwargs.enable_thinking"u8, false);
        options.Patch.Set("$.thinking_budget_tokens"u8, 0);
    }

    /// <summary>
    /// A chat history as the SDK's messages. Pictures still on a message go along as pictures (the main window has already
    /// turned them into a note when the model can't see).
    /// </summary>
    public static List<ChatMessage> Messages(IReadOnlyList<ConversationMessage> history) =>
        history.Select<ConversationMessage, ChatMessage>(m => m.Role switch
        {
            MessageRole.System    => new SystemChatMessage(m.Content),
            MessageRole.User      => m.Pictures is { Count: > 0 } pictures ? new UserChatMessage(WithPictures(m.Content, pictures)) : new UserChatMessage(m.Content),
            MessageRole.Assistant => new AssistantChatMessage(m.Content),
            _ => throw new ArgumentOutOfRangeException(nameof(history)),
        }).ToList();

    private static List<ChatMessageContentPart> WithPictures(string text, IReadOnlyList<string> pictures)
    {
        var parts = new List<ChatMessageContentPart>();
        if (text.Length > 0) parts.Add(ChatMessageContentPart.CreateTextPart(text));
        foreach (var picture in pictures.Where(File.Exists))
            parts.Add(ChatMessageContentPart.CreateImagePart(BinaryData.FromBytes(File.ReadAllBytes(picture)), ChatPictures.MediaType(picture)));
        return parts;
    }

    /// <summary>
    /// One plain reply (no tools): the answer's text pieces go to <paramref name="onText"/>, and the thinking, when the
    /// server streams it, to <paramref name="onThinking"/> as it grows. Throws what the SDK throws, including cancellation.
    /// </summary>
    public static async Task StreamReplyAsync(ChatClient client, IReadOnlyList<ConversationMessage> history, BackendType server,
        bool think, Action<string> onText, Action<string>? onThinking, CancellationToken ct)
    {
        var thinking = new ThinkingGatherer(onThinking);
        bool answering = false;
        await foreach (var update in StreamAsync(client, Messages(history), t => Options(t, server), think, ct))
        {
            thinking.Add(update);
            foreach (var part in update.ContentUpdate)
                if (part.Text is { Length: > 0 } text)
                {
                    if (!answering) { answering = true; thinking.Flush(); }
                    onText(text);
                }
        }
        thinking.Flush();
    }

    private static ChatCompletionOptions Options(bool think, BackendType server)
    {
        var options = new ChatCompletionOptions();
        if (!think) SkipThinking(options, server);
        return options;
    }

    /// <summary>The thinking in one streamed piece, or null: llama.cpp sends reasoning_content, Ollama reasoning.</summary>
    public static string? Thinking(StreamingChatCompletionUpdate update)
    {
        if (update.Patch.TryGetValue("$.choices[0].delta.reasoning_content"u8, out string? llama) && !string.IsNullOrEmpty(llama)) return llama;
        if (update.Patch.TryGetValue("$.choices[0].delta.reasoning"u8, out string? ollama) && !string.IsNullOrEmpty(ollama)) return ollama;
        return null;
    }

    /// <summary>
    /// Streams a reply. <paramref name="options"/> makes the request's options for "think" true or false; a server that
    /// refuses the request without thinking (an error before the first piece) is asked again the usual way, which is
    /// slower but answers.
    /// </summary>
    public static async IAsyncEnumerable<StreamingChatCompletionUpdate> StreamAsync(ChatClient client, IEnumerable<ChatMessage> messages,
        Func<bool, ChatCompletionOptions> options, bool think, [EnumeratorCancellation] CancellationToken ct)
    {
        var stream = client.CompleteChatStreamingAsync(messages, options(think), ct).GetAsyncEnumerator(ct);
        bool more;
        try { more = await stream.MoveNextAsync(); }
        // A chat template refusing the switch answers 400 or 500; a missing model, a wrong key or a stopped server
        // would fail the same way again, so those aren't asked twice
        catch (ClientResultException ex) when (!think && !ct.IsCancellationRequested && ex.Status is 400 or 422 or 500)
        {
            await stream.DisposeAsync();
            stream = client.CompleteChatStreamingAsync(messages, options(true), ct).GetAsyncEnumerator(ct);
            try { more = await stream.MoveNextAsync(); }
            catch { await stream.DisposeAsync(); throw; }
        }
        try
        {
            while (more)
            {
                yield return stream.Current;
                more = await stream.MoveNextAsync();
            }
        }
        finally { await stream.DisposeAsync(); }
    }

    /// <summary>Gathers streamed thinking and hands it on a few times a second (the thinking pill fills in as it grows).</summary>
    public sealed class ThinkingGatherer(Action<string>? show)
    {
        private readonly System.Text.StringBuilder _text = new();
        private DateTime _lastShown = DateTime.MinValue;
        private int _shownLength;

        public string Text => _text.ToString();

        public void Add(StreamingChatCompletionUpdate update)
        {
            if (Thinking(update) is not { } piece) return;
            _text.Append(piece);
            if ((DateTime.UtcNow - _lastShown).TotalMilliseconds <= 400) return;
            Flush();
        }

        /// <summary>Starts a new part (the next round of a tool-using reply), kept apart by a blank line.</summary>
        public void NewPart()
        {
            if (_text.Length > 0 && !_text.ToString().EndsWith("\n\n", StringComparison.Ordinal)) _text.Append("\n\n");
        }

        /// <summary>Shows whatever arrived since the last time (call it when the answer starts and at the end).</summary>
        public void Flush()
        {
            var text = _text.ToString().TrimEnd();
            if (text.Length == 0 || text.Length == _shownLength) return;
            _lastShown = DateTime.UtcNow;
            _shownLength = text.Length;
            show?.Invoke(text);
        }
    }
}

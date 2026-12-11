using System.ClientModel;
using System.Text;
using System.Text.Json;
using OpenAI;
using OpenAI.Chat;
using TalkBuddy.Backends;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Runs the agentic tool-calling loop for Ollama and llama.cpp backends.
/// Fires the same OnToken/OnComplete events as ILLMBackend, plus OnToolActivity for UI pills.
/// </summary>
public class AgentRunner
{
    private readonly AppSettings _settings;
    private readonly ToolExecutor _executor;

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
    public event Action<string>? OnThinkingComplete;  // the thinking so far, when the server streams it
    public event Action<string>? OnToolActivity;       // summary string shown as a chat pill

    /// <summary>
    /// Called before destructive file ops when RequireConfirmationOnWrite is enabled, and before every change once
    /// outside text was read (see <see cref="ToolTiering.Caution"/>).
    /// (toolName, path, contentPreview, caution or null) → true = proceed, false = cancel.
    /// Must marshal to UI thread internally.
    /// </summary>
    public Func<string, string, string, string?, Task<bool>>? ConfirmWrite;

    public AgentRunner(AppSettings settings, ToolExecutor executor)
    {
        _settings = settings;
        _executor = executor;
    }

    /// <summary>
    /// True when tool use is appropriate: tools enabled, workspace configured,
    /// and the active backend supports tool calling via OpenAI SDK.
    /// </summary>
    public bool IsActive =>
        _settings.ToolsEnabled &&
        !string.IsNullOrWhiteSpace(_settings.WorkspaceFolder) &&
        ServerCanRun;

    /// <summary>The chat engine talks the OpenAI way with tools (built-in engine, Ollama, llama.cpp server), files or not.</summary>
    public bool ServerCanRun =>
        _settings.BackendType == BackendType.Ollama || _settings.BackendType == BackendType.LlamaCpp
        || (_settings.BackendType == BackendType.BuiltIn && EngineBackend.Active is { IsModelLoaded: true });

    // ── The painting tool ─────────────────────────────────────────────────────

    public const string PaintToolName = "create_picture";

    /// <summary>The most of one tool result sent back to the model (the classic engine's runner keeps the same limit).</summary>
    private const int MaxToolResultChars = 8000;

    /// <summary>What the model is told when it can paint (alone, or after the file tools' etiquette).</summary>
    public const string PaintEtiquette =
        "You can paint pictures: when the person asks you to draw, paint, sketch or make a picture, call create_picture with a " +
        "description of it, and say a few words about it in the chat. Don't paint when they haven't asked for a picture.";

    /// <summary>
    /// The painting tool; <paramref name="words"/> is how long a description the person's picture model reads well, or, with
    /// <paramref name="tags"/>, how many tags (a tag style model such as Pony or Illustrious reads tags, not sentences).
    /// </summary>
    public static ChatTool PaintTool(int words, bool tags = false) => ChatTool.CreateFunctionTool(PaintToolName,
        "Paint a picture with the person's picture model; it appears in the chat right after your reply. Use it only when the person " +
        "asks you to draw, paint, sketch or make a picture. " + (tags
            ? $"Their picture model reads Danbooru-style tags, not sentences: describe the picture as at most {words} comma-separated " +
              "lowercase tags, starting with who or what is in it (1girl, 1boy, 1other, or no humans), then how it looks, the pose, the " +
              "setting, the light and the style. No quality words, brackets or weights."
            : $"Describe the picture in at most {words} words: the subject and how it looks, the setting, the light, colours and mood, and the style."),
        BinaryData.FromString(tags
            ? """{"type":"object","properties":{"description":{"type":"string","description":"What to paint, as comma-separated tags"}},"required":["description"]}"""
            : """{"type":"object","properties":{"description":{"type":"string","description":"What to paint, in plain words"}},"required":["description"]}"""));

    /// <summary>The model asked to paint: the description. Its reply ends there, and the main window paints the picture.</summary>
    public event Action<string>? OnPaintRequested;

    /// <param name="think">False when the person switched "think" off: each request asks the model not to think first.</param>
    /// <param name="fileTools">Offer the workspace file tools (Settings, Tools).</param>
    /// <param name="paintWords">Above 0: offer the painting tool, with descriptions of at most this many words.</param>
    /// <param name="paintTags">The picture model reads tags: the painting tool asks for at most <paramref name="paintWords"/> tags.</param>
    public async Task RunAsync(IReadOnlyList<ConversationMessage> history, ModelInfo? activeModel, CancellationToken ct, bool think = true,
        bool fileTools = true, int paintWords = 0, bool paintTags = false)
    {
        try
        {
            var maxTier    = ToolTiering.ResolveMaxTier(_settings, activeModel);
            var chatClient = CreateChatClient();
            var etiquette  = string.Join(" ", new[] { fileTools ? ToolTiering.Etiquette : "", paintWords > 0 ? PaintEtiquette : "" }.Where(e => e.Length > 0));
            var messages   = BuildMessages(history, etiquette);
            var server     = _settings.BackendType;
            ChatCompletionOptions Options(bool withThinking, bool withTools)
            {
                var options = withTools ? BuildOptions(maxTier, fileTools, paintWords, paintTags) : new ChatCompletionOptions();
                if (!withThinking) OpenAICompat.SkipThinking(options, server);
                return options;
            }

            // Only what was offered may run: with Tools off the model sees just the painting tool, and a file tool it
            // names anyway (a document can carry instructions) is refused, never run
            var offered = new HashSet<string>(fileTools ? ToolTiering.ToolsForTier(maxTier).Select(t => t.Name) : [], StringComparer.Ordinal);
            if (paintWords > 0) offered.Add(PaintToolName);

            await AgenticLoop(chatClient, messages, Options, think, maxTier, offered, history, ct);
        }
        catch (OperationCanceledException)
        {
            OnComplete?.Invoke("");
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"Agent error: {ex.Message}");
        }
    }

    // ── Core loop ─────────────────────────────────────────────────────────────

    private async Task AgenticLoop(
        ChatClient              chatClient,
        List<ChatMessage>       messages,
        Func<bool, bool, ChatCompletionOptions> options,   // (think, tools) -> the request's options
        bool                    think,
        int                     maxTier,
        IReadOnlySet<string>    offered,
        IReadOnlyList<ConversationMessage> history,
        CancellationToken       ct)
    {
        const int maxRounds = 10;  // safety cap: prevents infinite tool loops
        var read = new List<string>();   // outside text read this reply ("notes.txt", "a search"): changes then always ask
        // One thinking pill for the whole reply: each round's thinking is added to it
        var thinking = new OpenAICompat.ThinkingGatherer(text => OnThinkingComplete?.Invoke(text));

        for (int round = 0; round < maxRounds; round++)
        {
            var textSb       = new StringBuilder();
            var toolBuilders = new Dictionary<int, ToolCallBuilder>();
            var finishReason = ChatFinishReason.Stop;
            thinking.NewPart();

            await foreach (var update in OpenAICompat.StreamAsync(chatClient, messages, t => options(t, true), think, ct))
            {
                thinking.Add(update);
                // Accumulate text tokens
                foreach (var part in update.ContentUpdate)
                    if (part.Text is { Length: > 0 } t)
                    {
                        if (textSb.Length == 0) thinking.Flush();
                        OnToken?.Invoke(t);
                        textSb.Append(t);
                    }

                // Accumulate tool call deltas
                foreach (var tc in update.ToolCallUpdates)
                {
                    if (!toolBuilders.TryGetValue(tc.Index, out var builder))
                    {
                        builder = new ToolCallBuilder { Index = tc.Index };
                        toolBuilders[tc.Index] = builder;
                    }
                    if (tc.ToolCallId is { Length: > 0 } id)        builder.Id   = id;
                    if (tc.FunctionName is { Length: > 0 } name)     builder.Name = name;
                    var argsChunk = tc.FunctionArgumentsUpdate?.ToString();
                    if (!string.IsNullOrEmpty(argsChunk))
                        builder.Args.Append(argsChunk);
                }

                if (update.FinishReason.HasValue)
                    finishReason = update.FinishReason.Value;
            }

            // ── Text response: we're done ──
            if (finishReason != ChatFinishReason.ToolCalls || toolBuilders.Count == 0)
            {
                thinking.Flush();
                OnComplete?.Invoke(textSb.ToString());
                return;
            }

            // ── Tool calls: execute and loop ──
            var completedCalls = toolBuilders.Values
                .OrderBy(b => b.Index)
                .ToList();

            // Painting ends the reply: the picture follows it in the chat (no second round, so the chat model isn't needed
            // again while the picture model has the graphics card)
            if (offered.Contains(PaintToolName) && completedCalls.FirstOrDefault(c => c.Name == PaintToolName) is { } paint)
            {
                thinking.Flush();
                var description = ExtractStringArg(paint.Args.ToString(), "description").Trim();
                if (description.Length > 0) OnPaintRequested?.Invoke(description);
                OnComplete?.Invoke(textSb.ToString());
                return;
            }

            // Add the assistant's tool-call message to conversation history
            var chatToolCalls = completedCalls
                .Select(b => ChatToolCall.CreateFunctionToolCall(
                    b.Id, b.Name, BinaryData.FromString(b.Args.ToString())))
                .ToList();
            messages.Add(new AssistantChatMessage(chatToolCalls));

            // Execute each tool call
            foreach (var call in completedCalls)
            {
                ct.ThrowIfCancellationRequested();

                if (!offered.Contains(call.Name))
                {
                    messages.Add(new ToolChatMessage(call.Id, $"There's no tool called {call.Name} here. Reply in the chat instead."));
                    continue;
                }

                if (!ToolTiering.IsAllowed(call.Name, maxTier))
                {
                    var blocked = ToolTiering.BlockedMessage(call.Name, maxTier);
                    OnToolActivity?.Invoke($"🔒 {blocked}");
                    messages.Add(new ToolChatMessage(call.Id, blocked));
                    continue;
                }

                var argsJson = call.Args.ToString();
                var isWrite  = call.Name is "write_file" or "append_file" or "create_directory" or "edit_file" or "move_file" or "rename_file" or "copy_file";
                // open_file and delete_file confirm regardless of the RequireConfirmationOnWrite setting
                var alwaysConfirm = call.Name is "open_file" or "delete_file";
                // After reading outside text (or with documents or pictures in the chat), every change asks, with a caution
                var caution = alwaysConfirm || isWrite ? ToolTiering.Caution(history, read) : null;

                if ((alwaysConfirm || (isWrite && (_settings.RequireConfirmationOnWrite || caution is not null))) && ConfirmWrite is not null)
                {
                    // move_file has src/dst args, not path/content: show both in the dialog
                    var path    = call.Name is "move_file" or "copy_file"
                        ? ExtractStringArg(argsJson, "src")
                        : ExtractStringArg(argsJson, "path");
                    var preview = call.Name switch
                    {
                        "edit_file" => $"Find: {ExtractStringArg(argsJson, "find")}\n\nReplace with: {ExtractStringArg(argsJson, "replace")}",
                        "move_file" => $"Move to: {ExtractStringArg(argsJson, "dst")}",
                        "copy_file" => $"Copy to: {ExtractStringArg(argsJson, "dst")}",
                        "rename_file" => $"Rename to: {ExtractStringArg(argsJson, "new_name")}",
                        _           => ExtractStringArg(argsJson, "content"),
                    };
                    var allowed = await ConfirmWrite(call.Name, path, preview, caution);
                    if (!allowed)
                    {
                        OnToolActivity?.Invoke($"🚫 {call.Name}: cancelled by user");
                        messages.Add(new ToolChatMessage(call.Id, ToolTiering.DeclinedResult));
                        continue;
                    }
                }

                OnToolActivity?.Invoke($"🔧 {call.Name}…");
                var result = _executor.Execute(call.Name, argsJson, maxTier);

                var summary = BuildSummary(call.Name, argsJson, result);
                OnToolActivity?.Invoke($"✅ {summary}");
                // A huge result (a folder of thousands of files) would overflow the model's memory for the conversation
                if (result.Length > MaxToolResultChars)
                    result = result[..MaxToolResultChars] + Environment.NewLine + $"[Cut here: the result was {result.Length:N0} characters, more than fit.]";
                if (ToolTiering.BringsInOutsideText(call.Name))
                {
                    read.Add(ToolTiering.ReadWhat(call.Name, ExtractStringArg(argsJson, "path")));
                    result = ToolTiering.LabelOutsideText(call.Name, result);
                }
                messages.Add(new ToolChatMessage(call.Id, result));
            }
            // Loop: send tool results back to the model
        }

        // Hit round cap: ask for a final answer with no tools
        var finalSb = new StringBuilder();
        thinking.NewPart();

        await foreach (var update in OpenAICompat.StreamAsync(chatClient, messages, t => options(t, false), think, ct))
        {
            thinking.Add(update);
            foreach (var part in update.ContentUpdate)
                if (part.Text is { Length: > 0 } t)
                {
                    if (finalSb.Length == 0) thinking.Flush();
                    OnToken?.Invoke(t);
                    finalSb.Append(t);
                }
        }

        thinking.Flush();
        OnComplete?.Invoke(finalSb.ToString());
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private ChatClient CreateChatClient()
    {
        return _settings.BackendType switch
        {
            BackendType.Ollama => new OpenAIClient(
                new ApiKeyCredential("ollama"),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(_settings.OllamaUrl.TrimEnd('/') + "/v1")
                }).GetChatClient(_settings.OllamaModel),

            BackendType.LlamaCpp => new OpenAIClient(
                new ApiKeyCredential("none"),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(_settings.LlamaCppUrl.TrimEnd('/') + "/v1")
                }).GetChatClient("local"),

            BackendType.BuiltIn when EngineBackend.Active is { } engine => new OpenAIClient(
                new ApiKeyCredential(engine.ApiKey),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(engine.BaseUrl + "/v1")
                }).GetChatClient("local"),

            _ => throw new InvalidOperationException("AgentRunner only supports Ollama, llama.cpp and the built-in engine.")
        };
    }

    private static List<ChatMessage> BuildMessages(IReadOnlyList<ConversationMessage> history, string etiquette)
    {
        // Tool etiquette rides on the soul's system prompt (one system message keeps every chat template happy).
        // Pictures go along the same way as on the plain path
        var list = OpenAICompat.Messages(history.Select(m => m.Role == MessageRole.System
            ? m with { Content = m.Content + "\n\n" + etiquette } : m).ToList());
        if (!history.Any(m => m.Role == MessageRole.System))
            list.Insert(0, new SystemChatMessage(etiquette));
        return list;
    }

    private static ChatCompletionOptions BuildOptions(int maxTier, bool fileTools = true, int paintWords = 0, bool paintTags = false)
    {
        var options = new ChatCompletionOptions();
        if (paintWords > 0) options.Tools.Add(PaintTool(paintWords, paintTags));
        foreach (var tool in fileTools ? ToolTiering.ToolsForTier(maxTier) : [])
        {
            options.Tools.Add(ChatTool.CreateFunctionTool(
                functionName:        tool.Name,
                functionDescription: tool.Description,
                functionParameters:  BinaryData.FromObjectAsJson(tool.ParametersSchema)));
        }
        return options;
    }

    private static string BuildSummary(string toolName, string argsJson, string result)
    {
        var path = ExtractStringArg(argsJson, "path");
        return toolName switch
        {
            "read_file"        => $"read_file: {path}  ({result.Length:N0} chars)",
            "write_file"       => $"write_file: {path}",
            "append_file"      => $"append_file: {path}",
            "edit_file"        => $"edit_file: {path}",
            // Only claim "→ Recycle Bin" when the delete actually succeeded: otherwise
            // surface the executor's message (file not found, file in use, permanent delete)
            "delete_file"      => result.StartsWith("Sent to Recycle Bin", StringComparison.Ordinal)
                                    ? $"delete_file: {path} → Recycle Bin"
                                    : $"delete_file: {result}",
            "read_document"    => $"read_document: {path}  ({result.Length:N0} chars)",
            "calculate"        => $"calculate: {result}",
            "save_note"        => "save_note: remembered",
            "read_notes"       => "read_notes",
            "list_directory"   => $"list_directory: {path}",
            "create_directory" => $"create_directory: {path}",
            "open_file"        => $"open_file: {path}",
            "rename_file"      => $"rename_file: {ExtractStringArg(argsJson, "path")} → {ExtractStringArg(argsJson, "new_name")}",
            "copy_file"        => $"copy_file: {ExtractStringArg(argsJson, "src")} → {ExtractStringArg(argsJson, "dst")}",
            "get_file_info"    => $"get_file_info: {path}",
            "search"           => $"search: \"{ExtractStringArg(argsJson, "query")}\"  ({result.Split('\n').Length - 2} results)",
            "get_datetime"     => $"get_datetime: {result}",
            _                  => toolName
        };
    }

    private static string ExtractStringArg(string json, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var val) &&
                val.ValueKind == JsonValueKind.String)
                return val.GetString() ?? "";
        }
        catch { }
        return "";
    }

    // ── Inner type ────────────────────────────────────────────────────────────

    private sealed class ToolCallBuilder
    {
        public int           Index { get; set; }
        public string        Id    { get; set; } = "";
        public string        Name  { get; set; } = "";
        public StringBuilder Args  { get; }      = new();
    }
}

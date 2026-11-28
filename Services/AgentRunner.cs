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
    /// Called before destructive file ops when RequireConfirmationOnWrite is enabled.
    /// (toolName, path, contentPreview) → true = proceed, false = cancel.
    /// Must marshal to UI thread internally.
    /// </summary>
    public Func<string, string, string, Task<bool>>? ConfirmWrite;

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
        (_settings.BackendType == BackendType.Ollama || _settings.BackendType == BackendType.LlamaCpp
         || (_settings.BackendType == BackendType.BuiltIn && EngineBackend.Active is { IsModelLoaded: true }));

    /// <param name="think">False when the person switched "think" off: each request asks the model not to think first.</param>
    public async Task RunAsync(IReadOnlyList<ConversationMessage> history, ModelInfo? activeModel, CancellationToken ct, bool think = true)
    {
        try
        {
            var maxTier    = ToolTiering.ResolveMaxTier(_settings, activeModel);
            var chatClient = CreateChatClient();
            var messages   = BuildMessages(history);
            var server     = _settings.BackendType;
            ChatCompletionOptions Options(bool withThinking, bool withTools)
            {
                var options = withTools ? BuildOptions(maxTier) : new ChatCompletionOptions();
                if (!withThinking) OpenAICompat.SkipThinking(options, server);
                return options;
            }

            await AgenticLoop(chatClient, messages, Options, think, maxTier, ct);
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
        CancellationToken       ct)
    {
        const int maxRounds = 10;  // safety cap: prevents infinite tool loops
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

                if ((alwaysConfirm || (isWrite && _settings.RequireConfirmationOnWrite)) && ConfirmWrite is not null)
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
                    var allowed = await ConfirmWrite(call.Name, path, preview);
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

    private static List<ChatMessage> BuildMessages(IReadOnlyList<ConversationMessage> history)
    {
        // Tool etiquette rides on the soul's system prompt (one system message keeps every chat template happy).
        var list = history.Select<ConversationMessage, ChatMessage>(m => m.Role switch
        {
            MessageRole.System    => new SystemChatMessage(m.Content + "\n\n" + ToolTiering.Etiquette),
            MessageRole.User      => new UserChatMessage(m.Content),
            MessageRole.Assistant => new AssistantChatMessage(m.Content),
            _                     => new UserChatMessage(m.Content)
        }).ToList();
        if (!history.Any(m => m.Role == MessageRole.System))
            list.Insert(0, new SystemChatMessage(ToolTiering.Etiquette));
        return list;
    }

    private static ChatCompletionOptions BuildOptions(int maxTier)
    {
        var options = new ChatCompletionOptions();
        foreach (var tool in ToolTiering.ToolsForTier(maxTier))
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

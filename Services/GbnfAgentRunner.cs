using System.Text;
using System.Text.Json;
using TalkBuddy.Backends;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Agentic tool-calling loop for the LLamaSharp backend.
/// Uses prompt-engineering to enforce JSON output. Works with any instruction GGUF;
/// no tool-tuning required, no external server needed.
/// </summary>
public class GbnfAgentRunner
{
    private LLamaSharpBackend? _llm;
    private readonly ToolExecutor _executor;
    private readonly AppSettings  _settings;

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
#pragma warning disable CS0067
    public event Action<string>? OnThinkingComplete;  // never fires; exists for interface symmetry
#pragma warning restore CS0067
    public event Action<string>? OnToolActivity;

    /// <summary>Called before destructive writes when RequireConfirmationOnWrite is enabled.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmWrite;

    public bool IsActive =>
        _llm is { IsModelLoaded: true } &&
        _settings.ToolsEnabled &&
        !string.IsNullOrWhiteSpace(_settings.WorkspaceFolder) &&
        _settings.BackendType == BackendType.LLamaSharp;

    public GbnfAgentRunner(LLamaSharpBackend? llm, ToolExecutor executor, AppSettings settings)
    {
        _llm      = llm;
        _executor = executor;
        _settings = settings;
    }

    public void SetBackend(LLamaSharpBackend? llm) => _llm = llm;

    public async Task RunAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct)
    {
        try
        {
            await AgenticLoop(history, ct);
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

    private async Task AgenticLoop(IReadOnlyList<ConversationMessage> originalHistory, CancellationToken ct)
    {
        const int MaxIterations    = 8;
        const int MaxResultChars   = 8_000;
        const int MaxContextChars  = 40_000;

        var history = BuildAgentHistory(originalHistory);
        int contextCharsUsed = 0;

        for (int iter = 0; iter < MaxIterations; iter++)
        {
            ct.ThrowIfCancellationRequested();

            if (_llm is null) { OnError?.Invoke("No model loaded."); return; }

            var prompt = _llm.BuildPrompt(history);
            if (string.IsNullOrEmpty(prompt)) { OnError?.Invoke("No model loaded."); return; }

            var raw  = await _llm.CompleteAsync(prompt, ct);
            var json = ExtractJson(raw);

            ModelTurn turn;
            if (!TryParseEnvelope(json, out turn))
                turn = ModelTurn.AsMessage(raw.Trim());  // graceful fallback: treat as plain text

            if (turn.IsMessage)
            {
                // Stream final response in small chunks with a short delay for typewriter feel
                foreach (var chunk in SplitIntoChunks(turn.Content, 4))
                {
                    OnToken?.Invoke(chunk);
                    await Task.Delay(20); // ~50 chars/sec; no ct so stop doesn't cut off mid-word
                }
                OnComplete?.Invoke(turn.Content);
                return;
            }

            // ── Tool call ──
            history.Add(new ConversationMessage(MessageRole.Assistant, json));

            var (actStart, actDone) = ActivityMessages(turn.Name, turn.ArgsJson);
            OnToolActivity?.Invoke(actStart);

            // Confirm destructive writes
            if (IsWriteOp(turn.Name) && _settings.RequireConfirmationOnWrite && ConfirmWrite is not null)
            {
                var path    = TryGetArg(turn.ArgsJson, "path") ?? turn.Name;
                var content = TryGetArg(turn.ArgsJson, "content") ?? "";
                if (!await ConfirmWrite(turn.Name, path, content))
                {
                    OnToolActivity?.Invoke("⚪ Cancelled");
                    history.Add(new ConversationMessage(MessageRole.User,
                        "[Tool result]\nUser cancelled this operation."));
                    continue;
                }
            }

            var result = _executor.Execute(turn.Name, turn.ArgsJson);

            // Hard truncation — keeps context from exploding across multi-round loops
            if (result.Length > MaxResultChars)
                result = result[..MaxResultChars] +
                    $"\n\n[Truncated — full result is {result.Length:N0} chars. Ask for a specific section if you need more.]";

            contextCharsUsed += result.Length;
            if (contextCharsUsed > MaxContextChars)
            {
                OnComplete?.Invoke(
                    "This task involves more data than I can work through at once. " +
                    "Try asking about a specific part of the file, or a smaller folder.");
                return;
            }

            OnToolActivity?.Invoke(actDone);
            history.Add(new ConversationMessage(MessageRole.User,
                $"[Tool result for {turn.Name}]\n{result}"));
        }

        OnComplete?.Invoke(
            "I ran out of steps before finishing. " +
            "Try a simpler request, or break it into smaller pieces.");
    }

    // ── History building ──────────────────────────────────────────────────────

    private List<ConversationMessage> BuildAgentHistory(IReadOnlyList<ConversationMessage> original)
    {
        var list      = new List<ConversationMessage>(original.Count + 1);
        bool hasSystem = false;

        foreach (var msg in original)
        {
            if (msg.Role == MessageRole.System && !hasSystem)
            {
                // Append tool definitions to the soul's existing system prompt
                list.Add(new ConversationMessage(MessageRole.System,
                    msg.Content + "\n\n" + ToolSystemPrompt));
                hasSystem = true;
            }
            else
            {
                list.Add(msg);
            }
        }

        if (!hasSystem)
            list.Insert(0, new ConversationMessage(MessageRole.System, ToolSystemPrompt));

        return list;
    }

    private const string ToolSystemPrompt = """
        You have access to files in the user's workspace folder.
        You MUST respond with a single JSON object — nothing else, no prose before or after.

        To reply to the user:
          {"type":"message","content":"your reply here"}

        To use a tool:
          {"type":"tool_call","name":"<tool>","args":{...}}

        Available tools:
        - read_file(path): Read the contents of a file. Returns the text.
        - write_file(path, content): Create or overwrite a file with new content.
        - append_file(path, content): Add text to the end of a file.
        - list_directory(path): List files in a folder. Use "." for the workspace root.
        - create_directory(path): Create a new folder in the workspace.
        - move_file(src, dst): Move or rename a file within the workspace.

        All paths are relative to the workspace root.
        After a tool runs you will receive its result, then decide your next step.
        When the task is complete, respond with a "message".
        """;

    // ── Parsing ───────────────────────────────────────────────────────────────

    private static bool TryParseEnvelope(string json, out ModelTurn turn)
    {
        try
        {
            using var doc  = JsonDocument.Parse(json);
            var       root = doc.RootElement;
            turn = root.GetProperty("type").GetString() switch
            {
                "message"   => ModelTurn.AsMessage(root.GetProperty("content").GetString() ?? ""),
                "tool_call" => ModelTurn.AsTool(
                    root.GetProperty("name").GetString()!,
                    root.GetProperty("args").GetRawText()),
                _ => ModelTurn.AsMessage(json)
            };
            return true;
        }
        catch
        {
            turn = ModelTurn.AsMessage(json);
            return false;
        }
    }

    private static string ExtractJson(string raw)
    {
        // Grammar produces clean JSON, but strip any stray leading/trailing tokens just in case
        var start = raw.IndexOf('{');
        var end   = raw.LastIndexOf('}');
        return start >= 0 && end > start ? raw[start..(end + 1)] : raw.Trim();
    }

    // ── Activity messages ─────────────────────────────────────────────────────

    private static (string start, string done) ActivityMessages(string tool, string argsJson)
    {
        var path = TryGetArg(argsJson, "path") ?? "";
        var src  = TryGetArg(argsJson, "src")  ?? "";
        var dst  = TryGetArg(argsJson, "dst")  ?? "";
        return tool switch
        {
            "read_file"      => ($"📖 Reading {path}…",         $"✓ Read {path}"),
            "write_file"     => ($"✏️ Saving {path}…",          $"✓ Saved {path}"),
            "append_file"    => ($"✏️ Updating {path}…",        $"✓ Updated {path}"),
            "list_directory" => ("📂 Listing files…",           "✓ Listed files"),
            "move_file"      => ($"📦 Moving {src} → {dst}…",   $"✓ Moved {src} → {dst}"),
            _                => ($"⚙️ Running {tool}…",         "✓ Done"),
        };
    }

    private static bool IsWriteOp(string tool) =>
        tool is "write_file" or "append_file" or "move_file";

    private static string? TryGetArg(string argsJson, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.TryGetProperty(key, out var val) &&
                val.ValueKind == JsonValueKind.String)
                return val.GetString();
        }
        catch { }
        return null;
    }

    private static IEnumerable<string> SplitIntoChunks(string text, int size)
    {
        for (int i = 0; i < text.Length; i += size)
            yield return text.Substring(i, Math.Min(size, text.Length - i));
    }

    // ── Inner type ────────────────────────────────────────────────────────────

    private sealed class ModelTurn
    {
        public bool   IsMessage { get; private init; }
        public string Content   { get; private init; } = "";
        public string Name      { get; private init; } = "";
        public string ArgsJson  { get; private init; } = "{}";

        public static ModelTurn AsMessage(string content) =>
            new() { IsMessage = true, Content = content };

        public static ModelTurn AsTool(string name, string argsJson) =>
            new() { IsMessage = false, Name = name, ArgsJson = argsJson };
    }
}

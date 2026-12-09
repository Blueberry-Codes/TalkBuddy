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

    /// <summary>Called before destructive writes when RequireConfirmationOnWrite is enabled, and before every change
    /// once outside text was read (toolName, path, preview, caution or null; see <see cref="ToolTiering.Caution"/>).</summary>
    public Func<string, string, string, string?, Task<bool>>? ConfirmWrite;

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

    public async Task RunAsync(IReadOnlyList<ConversationMessage> history, ModelInfo? activeModel, CancellationToken ct)
    {
        try
        {
            var maxTier = ToolTiering.ResolveMaxTier(_settings, activeModel);
            await AgenticLoop(history, maxTier, ct);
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

    private async Task AgenticLoop(IReadOnlyList<ConversationMessage> originalHistory, int maxTier, CancellationToken ct)
    {
        const int MaxIterations    = 8;
        const int MaxResultChars   = 8_000;
        const int MaxContextChars  = 40_000;

        var history = BuildAgentHistory(originalHistory, maxTier);
        int contextCharsUsed = 0;
        var read = new List<string>();   // outside text read this reply: changes then always ask (ToolTiering.Caution)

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
                await StreamMessageAsync(turn.Content, ct);
                OnComplete?.Invoke(turn.Content);
                return;
            }

            // ── Tool call ──
            history.Add(new ConversationMessage(MessageRole.Assistant, json));

            if (!ToolTiering.IsAllowed(turn.Name, maxTier))
            {
                var blocked = ToolTiering.BlockedMessage(turn.Name, maxTier);
                OnToolActivity?.Invoke($"🔒 {blocked}");
                history.Add(new ConversationMessage(MessageRole.User, $"[Tool result for {turn.Name}]\n{blocked}"));
                continue;
            }

            var (actStart, actDone) = ActivityMessages(turn.Name, turn.ArgsJson);
            OnToolActivity?.Invoke(actStart);

            // Confirm destructive writes: open_file and delete_file always require
            // confirmation regardless of the RequireConfirmationOnWrite setting
            // After reading outside text (or with documents or pictures in the chat), every change asks, with a caution
            var caution = turn.Name is "open_file" or "delete_file" || IsWriteOp(turn.Name) ? ToolTiering.Caution(originalHistory, read) : null;
            var needsConfirm = turn.Name is "open_file" or "delete_file"
                || (IsWriteOp(turn.Name) && (_settings.RequireConfirmationOnWrite || caution is not null));
            if (needsConfirm && ConfirmWrite is not null)
            {
                // move_file has src/dst args, not path/content: show both in the dialog
                var path    = TryGetArg(turn.ArgsJson, "path")
                    ?? TryGetArg(turn.ArgsJson, "src") ?? turn.Name;
                var content = turn.Name switch
                {
                    "edit_file" => $"Find: {TryGetArg(turn.ArgsJson, "find")}\n\nReplace with: {TryGetArg(turn.ArgsJson, "replace")}",
                    "move_file" => $"Move to: {TryGetArg(turn.ArgsJson, "dst")}",
                    "copy_file" => $"Copy to: {TryGetArg(turn.ArgsJson, "dst")}",
                    "rename_file" => $"Rename to: {TryGetArg(turn.ArgsJson, "new_name")}",
                    _           => TryGetArg(turn.ArgsJson, "content") ?? "",
                };
                if (!await ConfirmWrite(turn.Name, path, content, caution))
                {
                    OnToolActivity?.Invoke("⚪ Cancelled");
                    history.Add(new ConversationMessage(MessageRole.User,
                        "[Tool result]\n" + ToolTiering.DeclinedResult));
                    continue;
                }
            }

            var result = _executor.Execute(turn.Name, turn.ArgsJson, maxTier);

            // Hard truncation: keeps context from exploding across multi-round loops
            if (result.Length > MaxResultChars)
                result = result[..MaxResultChars] +
                    $"\n\n[Truncated: full result is {result.Length:N0} chars. Ask for a specific section if you need more.]";

            contextCharsUsed += result.Length;
            if (contextCharsUsed > MaxContextChars)
            {
                OnComplete?.Invoke(
                    "This task involves more data than I can work through at once. " +
                    "Try asking about a specific part of the file, or a smaller folder.");
                return;
            }

            // delete_file's canned "✓ Sent to the Recycle Bin" pill would lie on failure
            // (file not found / in use) or on the non-Windows permanent-delete path,
            // show the executor's actual message instead
            if (turn.Name == "delete_file" && !result.StartsWith("Sent to Recycle Bin", StringComparison.Ordinal))
                actDone = result.StartsWith("Deleted permanently", StringComparison.Ordinal)
                    ? $"✓ {result}"
                    : $"⚠ {result}";

            OnToolActivity?.Invoke(actDone);
            if (ToolTiering.BringsInOutsideText(turn.Name))
            {
                read.Add(ToolTiering.ReadWhat(turn.Name, TryGetArg(turn.ArgsJson, "path")));
                result = ToolTiering.LabelOutsideText(turn.Name, result);
            }
            history.Add(new ConversationMessage(MessageRole.User,
                $"[Tool result for {turn.Name}]\n{result}"));
        }

        OnComplete?.Invoke(
            "I ran out of steps before finishing. " +
            "Try a simpler request, or break it into smaller pieces.");
    }

    // ── History building ──────────────────────────────────────────────────────

    private List<ConversationMessage> BuildAgentHistory(IReadOnlyList<ConversationMessage> original, int maxTier)
    {
        var list      = new List<ConversationMessage>(original.Count + 1);
        bool hasSystem = false;
        var toolPrompt = BuildToolSystemPrompt(maxTier);

        foreach (var msg in original)
        {
            if (msg.Role == MessageRole.System && !hasSystem)
            {
                // Append tool definitions to the soul's existing system prompt
                list.Add(new ConversationMessage(MessageRole.System,
                    msg.Content + "\n\n" + toolPrompt));
                hasSystem = true;
            }
            else
            {
                list.Add(msg);
            }
        }

        if (!hasSystem)
            list.Insert(0, new ConversationMessage(MessageRole.System, toolPrompt));

        return list;
    }

    // Generated from ToolExecutor.AllTools (filtered to the resolved tier) so this list can
    // never drift out of sync with the executor: a hand-written copy here previously exposed
    // only 6 of 12 tools, and a static list would ignore tiering entirely.
    private static string BuildToolSystemPrompt(int maxTier)
    {
        var sb = new StringBuilder();
        sb.Append("""
            You have access to files in the user's workspace folder.
            You MUST respond with a single JSON object: nothing else, no prose before or after.

            To reply to the user:
              {"type":"message","content":"your reply here"}

            To use a tool:
              {"type":"tool_call","name":"<tool>","args":{...}}

            Available tools:

            """);
        foreach (var tool in ToolTiering.ToolsForTier(maxTier))
        {
            var props = tool.ParametersSchema["properties"] as System.Text.Json.Nodes.JsonObject;
            var args  = props is null ? "" : string.Join(", ", props.Select(p => p.Key));
            sb.AppendLine($"- {tool.Name}({args}): {tool.Description}");
        }
        sb.Append("""

            All paths are relative to the workspace root.
            After a tool runs you will receive its result, then decide your next step.
            When the task is complete, respond with a "message".

            """);
        sb.Append(ToolTiering.Etiquette);
        return sb.ToString();
    }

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

    private static readonly System.Text.RegularExpressions.Regex _thinkRx = new(
        @"<think>[\s\S]*?</think>|<\|channel>[\s\S]*?<channel\|>",
        System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex _unclosedThinkRx = new(
        @"<think>[\s\S]*$|<\|channel>[\s\S]*$",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string ExtractJson(string raw)
    {
        // Strip reasoning blocks first: braces inside <think> text would break the first-'{' to last-'}' scan
        raw = _thinkRx.Replace(raw, "");
        raw = _unclosedThinkRx.Replace(raw, "");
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
            "read_file"        => ($"📖 Reading {path}…",         $"✓ Read {path}"),
            "write_file"       => ($"✏️ Saving {path}…",          $"✓ Saved {path}"),
            "append_file"      => ($"✏️ Updating {path}…",        $"✓ Updated {path}"),
            "list_directory"   => ("📂 Listing files…",           "✓ Listed files"),
            "create_directory" => ($"📂 Creating {path}…",        $"✓ Created {path}"),
            "move_file"        => ($"📦 Moving {src} → {dst}…",   $"✓ Moved {src} → {dst}"),
            "rename_file"      => ($"🏷 Renaming {path}…",        $"✓ Renamed {path}"),
            "copy_file"        => ($"📋 Copying {src} → {dst}…",  $"✓ Copied {src} → {dst}"),
            "get_file_info"    => ($"🔎 Checking {path}…",        $"✓ Checked {path}"),
            "search"           => ("🔍 Searching…",               "✓ Search complete"),
            "get_datetime"     => ("🕐 Checking the time…",       "✓ Got the time"),
            "open_file"        => ($"📂 Opening {path}…",         $"✓ Opened {path}"),
            "edit_file"        => ($"✏️ Editing {path}…",         $"✓ Edited {path}"),
            "delete_file"      => ($"🗑 Deleting {path}…",        $"✓ Sent {path} to the Recycle Bin"),
            "read_document"    => ($"📄 Reading {path}…",         $"✓ Read {path}"),
            "calculate"        => ("🧮 Calculating…",             "✓ Calculated"),
            "save_note"        => ("📝 Remembering…",             "✓ Noted"),
            "read_notes"       => ("📖 Checking my notes…",       "✓ Read notes"),
            _                  => ($"⚙️ Running {tool}…",         "✓ Done"),
        };
    }

    private static bool IsWriteOp(string tool) =>
        tool is "write_file" or "append_file" or "create_directory" or "move_file" or "edit_file"
            or "rename_file" or "copy_file";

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

    private async Task StreamMessageAsync(string content, CancellationToken ct)
    {
        foreach (var chunk in SplitIntoChunks(content, 4))
        {
            ct.ThrowIfCancellationRequested();
            OnToken?.Invoke(chunk);
            await Task.Delay(20, ct);
        }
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

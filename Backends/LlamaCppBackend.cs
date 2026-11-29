using System.ClientModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenAI;
using OpenAI.Chat;
using TalkBuddy.Services;
using TalkBuddy.Models;

namespace TalkBuddy.Backends;

public class LlamaCppBackend : ILLMBackend
{
    private readonly AppSettings _settings;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
    public event Action<string>? OnThinkingComplete;

    public bool SupportsModelListing => true;
    public bool SupportsToolCalling  => true;

    public LlamaCppBackend(AppSettings settings) => _settings = settings;

    public async Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        // Ask the running server what model it has loaded.
        try
        {
            var url  = _settings.LlamaCppUrl.TrimEnd('/') + "/v1/models";
            var json = await _http.GetStringAsync(url, ct);
            using var doc  = JsonDocument.Parse(json);
            var       data = doc.RootElement.GetProperty("data");
            var       list = new List<ModelInfo>();
            foreach (var m in data.EnumerateArray())
            {
                var id          = m.GetProperty("id").GetString() ?? "";
                var displayName = Path.GetFileName(id) is { Length: > 0 } fn ? fn : id;
                // The server usually returns "id" as a real local path to the loaded GGUF,
                // if so we can get its exact size (needed for tool-tiering); otherwise 0
                // (ToolTiering treats unknown size as "assume Standard").
                // A \\server\share path would make Windows connect to that computer just to look: local paths only
                bool local = Path.IsPathFullyQualified(id) && !id.StartsWith(@"\\", StringComparison.Ordinal) && !id.StartsWith("//", StringComparison.Ordinal);
                var sizeBytes = local && File.Exists(id) ? new FileInfo(id).Length : 0;
                list.Add(new ModelInfo(id, displayName, "llama.cpp", BackendType.LlamaCpp, SizeBytes: sizeBytes));
            }
            return list;
        }
        catch
        {
            // Server not reachable: fall back to scanning local GGUF folder so the
            // picker shows something useful even if the server hasn't started yet.
        }

        try
        {
            return ModelFolders.FindModels(_settings)
                .Select(f => new ModelInfo(f, ModelFolders.DisplayName(f), "local GGUF", BackendType.LlamaCpp,
                    SizeBytes: ModelFolders.ModelSize(f)))
                .ToList();
        }
        catch { return []; }
    }

    public Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendCoreAsync(history, think: true, ct);
    public Task SendWithoutThinkingAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendCoreAsync(history, think: false, ct);
    public bool CanSkipThinking => true;

    /// <summary>A llama.cpp server started with a vision file says so on /props ("modalities": {"vision": true}).</summary>
    public async Task<bool> CanSeePicturesAsync(CancellationToken ct) =>
        await PropsAsync(ct) is { } props && props.TryGetProperty("modalities", out var m) && m.ValueKind == JsonValueKind.Object
            && m.TryGetProperty("vision", out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>The server's chat template (on /props) knows tools.</summary>
    public async Task<bool> TakesToolsAsync(CancellationToken ct) =>
        await PropsAsync(ct) is { } props && props.TryGetProperty("chat_template", out var t) && t.ValueKind == JsonValueKind.String
            && (t.GetString() ?? "").Contains("tools", StringComparison.Ordinal);

    private async Task<JsonElement?> PropsAsync(CancellationToken ct)
    {
        try
        {
            var json = await _http.GetStringAsync(_settings.LlamaCppUrl.TrimEnd('/') + "/props", ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch { return null; }
    }

    private async Task SendCoreAsync(IReadOnlyList<ConversationMessage> history, bool think, CancellationToken ct)
    {
        var sb = new StringBuilder();
        try
        {
            var endpoint = _settings.LlamaCppUrl.TrimEnd('/') + "/v1";
            var client = new OpenAIClient(
                new ApiKeyCredential("none"),
                new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
            await OpenAICompat.StreamReplyAsync(client.GetChatClient("local"), history, BackendType.LlamaCpp, think,
                t => { OnToken?.Invoke(t); sb.Append(t); }, thinking => OnThinkingComplete?.Invoke(thinking), ct);
            OnComplete?.Invoke(sb.ToString());
        }
        catch (OperationCanceledException) { OnComplete?.Invoke(sb.ToString()); }
        catch (Exception ex)
        {
            OnError?.Invoke($"llama.cpp error: {ex.Message}");
        }
    }
}

using System.ClientModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenAI;
using OpenAI.Chat;
using TalkBuddy.Models;

namespace TalkBuddy.Backends;

public class LlamaCppBackend : ILLMBackend
{
    private readonly AppSettings _settings;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
#pragma warning disable CS0067
    public event Action<string>? OnThinkingComplete;
#pragma warning restore CS0067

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
                // The server usually returns "id" as a real local path to the loaded GGUF —
                // if so we can get its exact size (needed for tool-tiering); otherwise 0
                // (ToolTiering treats unknown size as "assume Standard").
                var sizeBytes = File.Exists(id) ? new FileInfo(id).Length : 0;
                list.Add(new ModelInfo(id, displayName, "llama.cpp", BackendType.LlamaCpp, SizeBytes: sizeBytes));
            }
            return list;
        }
        catch
        {
            // Server not reachable — fall back to scanning local GGUF folder so the
            // picker shows something useful even if the server hasn't started yet.
        }

        try
        {
            var folder = _settings.ModelsFolder;
            if (!Directory.Exists(folder)) return [];
            return Directory.GetFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly)
                .Where(f => !Path.GetFileName(f).StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f)
                .Select(f => new ModelInfo(f, Path.GetFileName(f), "local GGUF", BackendType.LlamaCpp,
                    SizeBytes: new FileInfo(f).Length))
                .ToList();
        }
        catch { return []; }
    }

    public async Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct)
    {
        var sb = new StringBuilder();
        try
        {
            var endpoint = _settings.LlamaCppUrl.TrimEnd('/') + "/v1";
            var client = new OpenAIClient(
                new ApiKeyCredential("none"),
                new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
            var chatClient = client.GetChatClient("local");

            var messages = history.Select<ConversationMessage, ChatMessage>(m => m.Role switch
            {
                MessageRole.System    => new SystemChatMessage(m.Content),
                MessageRole.User      => new UserChatMessage(m.Content),
                MessageRole.Assistant => new AssistantChatMessage(m.Content),
                _ => throw new ArgumentOutOfRangeException()
            }).ToList();

            await foreach (var update in chatClient.CompleteChatStreamingAsync(messages, cancellationToken: ct))
            {
                foreach (var part in update.ContentUpdate)
                {
                    if (part.Text is { Length: > 0 } t)
                    {
                        OnToken?.Invoke(t);
                        sb.Append(t);
                    }
                }
            }
            OnComplete?.Invoke(sb.ToString());
        }
        catch (OperationCanceledException) { OnComplete?.Invoke(sb.ToString()); }
        catch (Exception ex)
        {
            OnError?.Invoke($"llama.cpp error: {ex.Message}");
        }
    }
}

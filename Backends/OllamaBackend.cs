using System.ClientModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenAI;
using OpenAI.Chat;
using TalkBuddy.Models;

namespace TalkBuddy.Backends;

public class OllamaBackend : ILLMBackend
{
    private readonly AppSettings _settings;
    private static readonly HttpClient _http = new();

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
#pragma warning disable CS0067
    public event Action<string>? OnThinkingComplete;
#pragma warning restore CS0067

    public bool SupportsModelListing => true;
    public bool SupportsToolCalling  => true;

    public OllamaBackend(AppSettings settings) => _settings = settings;

    public async Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        try
        {
            var url = _settings.OllamaUrl.TrimEnd('/') + "/api/tags";
            var json = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var models = doc.RootElement.GetProperty("models");
            var list = new List<ModelInfo>();
            foreach (var m in models.EnumerateArray())
            {
                var id = m.GetProperty("name").GetString() ?? "";
                var size = m.TryGetProperty("size", out var s)
                    ? FormatSize(s.GetInt64())
                    : "";
                list.Add(new ModelInfo(id, id, size, BackendType.Ollama));
            }
            return list;
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"Could not list Ollama models: {ex.Message}");
            return [];
        }
    }

    public async Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct)
    {
        var sb = new StringBuilder();
        try
        {
            var endpoint = _settings.OllamaUrl.TrimEnd('/') + "/v1";
            var client = new OpenAIClient(
                new ApiKeyCredential("ollama"),
                new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
            var chatClient = client.GetChatClient(_settings.OllamaModel);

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
            OnError?.Invoke($"Ollama error: {ex.Message}");
        }
    }

    private static string FormatSize(long bytes)
    {
        return bytes switch
        {
            >= 1_000_000_000 => $"{bytes / 1_000_000_000.0:F1} GB",
            >= 1_000_000     => $"{bytes / 1_000_000.0:F0} MB",
            _                => $"{bytes / 1_000.0:F0} KB"
        };
    }
}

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
    public event Action<string>? OnThinkingComplete;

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
                var sizeBytes = m.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                list.Add(new ModelInfo(id, id, FormatSize(sizeBytes), BackendType.Ollama, SizeBytes: sizeBytes));
            }
            return list;
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"Could not list Ollama models: {ex.Message}");
            return [];
        }
    }

    public Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendCoreAsync(history, think: true, ct);
    public Task SendWithoutThinkingAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendCoreAsync(history, think: false, ct);
    public bool CanSkipThinking => true;

    /// <summary>Ollama lists a model's abilities on /api/show; "vision" means it can be shown pictures.</summary>
    public async Task<bool> CanSeePicturesAsync(CancellationToken ct) => (await AbilitiesAsync(ct)).Contains("vision");

    /// <summary>"tools" among the model's abilities.</summary>
    public async Task<bool> TakesToolsAsync(CancellationToken ct) => (await AbilitiesAsync(ct)).Contains("tools");

    private async Task<HashSet<string>> AbilitiesAsync(CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            using var body = new StringContent(JsonSerializer.Serialize(new { model = _settings.OllamaModel }), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(_settings.OllamaUrl.TrimEnd('/') + "/api/show", body, limit.Token);
            if (!resp.IsSuccessStatusCode) return [];
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(limit.Token));
            return doc.RootElement.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array
                ? caps.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToHashSet()
                : [];
        }
        catch { return []; }
    }

    private async Task SendCoreAsync(IReadOnlyList<ConversationMessage> history, bool think, CancellationToken ct)
    {
        var sb = new StringBuilder();
        try
        {
            var endpoint = _settings.OllamaUrl.TrimEnd('/') + "/v1";
            var client = new OpenAIClient(
                new ApiKeyCredential("ollama"),
                new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
            await OpenAICompat.StreamReplyAsync(client.GetChatClient(_settings.OllamaModel), history, BackendType.Ollama, think,
                t => { OnToken?.Invoke(t); sb.Append(t); }, thinking => OnThinkingComplete?.Invoke(thinking), ct);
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

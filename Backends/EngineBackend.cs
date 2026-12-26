using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Backends;

/// <summary>
/// The built-in engine (llama.cpp's llama-server, run by <see cref="EngineHost"/>). From the person's
/// side it works like the classic in-process engine: pick a model file and it loads. Underneath it is
/// a separate local process, which gives fresh llama.cpp builds (new model families sooner), cached
/// conversations (only the new message is read each turn), real chat templates, native tool calling,
/// and a crash that can't take TalkBuddy down with it.
/// Replies stream over a local SSE connection; the model's thinking (reasoning_content) is shown in
/// the thinking pill and kept out of the answer.
/// </summary>
public sealed class EngineBackend : ILocalModelBackend
{
    private readonly AppSettings _settings;
    private readonly EngineHost _host = new();
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The engine currently serving chat (the tool runner talks to the same process).</summary>
    public static EngineBackend? Active { get; private set; }

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
    public event Action<string>? OnThinkingComplete;
    public event Action<string>? OnLoadStatus;
    public event Action<double>? OnLoadProgress;

    public bool SupportsModelListing => true;
    public bool SupportsToolCalling => true;
    public bool IsModelLoaded => _host.IsRunning;
    public Exception? LastLoadException { get; private set; }
    public bool CpuFallbackActive => false;   // --fit splits work between card and processor by itself
    public string BaseUrl => _host.BaseUrl;
    public string ApiKey => _host.ApiKey;
    public string? LoadedModelPath => _host.ModelPath;

    public static bool IsInstalled => EngineHost.FindServer() is not null;

    public EngineBackend(AppSettings settings)
    {
        _settings = settings;
        _host.Exited += reason => OnLoadStatus?.Invoke(reason + " Send again to restart it.");
    }

    public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        IReadOnlyList<ModelInfo> list = ModelFolders.FindModels(_settings).Select(f =>
        {
            long size = ModelFolders.ModelSize(f);
            return new ModelInfo(f, ModelFolders.DisplayName(f), FormatSize(size), BackendType.BuiltIn, SizeBytes: size);
        }).ToList();
        return Task.FromResult(list);
    }

    public async Task LoadModelAsync(string ggufPath, CancellationToken ct = default)
    {
        LastLoadException = null;
        try
        {
            await _host.StartAsync(ggufPath, _settings.ContextAuto ? 0 : (int)Math.Max(_settings.ContextSize, 8192), ct, s => OnLoadStatus?.Invoke(s),
                p => OnLoadProgress?.Invoke(p));
            Active = this;
            OnLoadStatus?.Invoke($"Ready: {Path.GetFileNameWithoutExtension(ggufPath)} (built-in engine)");
        }
        catch (OperationCanceledException) { _host.Stop(); throw; }
        catch (Exception ex)
        {
            LastLoadException = ex;
            _host.Stop();
        }
    }

    public void UnloadModel()
    {
        _host.Stop();
        if (ReferenceEquals(Active, this)) Active = null;
    }

    public void Dispose() => UnloadModel();

    public Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendCoreAsync(history, think: true, ct);

    public Task SendWithoutThinkingAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct) => SendCoreAsync(history, think: false, ct);
    public bool CanSkipThinking => true;

    /// <summary>The chat model's file: the one running, or the last one chosen while it rests.</summary>
    public string? ModelFile => _host.ModelPath ?? _settings.LastModelPath;
    public string? ModelFileForPictures => ModelFile;

    /// <summary>The chat model's vision file (mmproj), or null when it has none (also while the model rests for pictures).</summary>
    public string? VisionFile => VisionFiles.FindFor(_host.ModelPath ?? _settings.LastModelPath) is { } found
        && !string.Equals(found, _visionThatFailed, StringComparison.OrdinalIgnoreCase) ? found : null;

    // A vision file the engine refused: not offered again this session (each try costs two model loads)
    private string? _visionThatFailed;

    public Task<bool> CanSeePicturesAsync(CancellationToken ct) => Task.FromResult(VisionFile is not null);

    public Task<bool> TakesToolsAsync(CancellationToken ct) =>
        Task.FromResult(GgufReader.Read(_host.ModelPath ?? _settings.LastModelPath) is { TemplateHasTools: true });

    /// <summary>
    /// The engine starts without the vision file (about 1 GB of graphics memory); the first turn with a picture restarts it
    /// with the file, keeping the model and its conversation memory. If that fails, the model comes back without it.
    /// </summary>
    public async Task PrepareForPicturesAsync(Action<string>? status, CancellationToken ct)
    {
        if (_host.ModelPath is not { } model || _host.ProjectorPath is not null || VisionFile is not { } vision) return;
        var context = _host.ContextSize;
        status?.Invoke("Getting ready to look at pictures (the first time takes a few seconds)…");
        try
        {
            await _host.StartAsync(model, context, ct, s => OnLoadStatus?.Invoke(s), p => OnLoadProgress?.Invoke(p), vision);
            Active = this;
        }
        catch (OperationCanceledException)
        {
            // Stopped while restarting: no half-started engine is left holding the card; the next message reloads the model
            _host.Stop();
            throw;
        }
        catch (Exception ex)
        {
            _visionThatFailed = vision;
            status?.Invoke("The picture reader didn't start; bringing the model back without it…");
            try
            {
                await _host.StartAsync(model, context, ct, s => OnLoadStatus?.Invoke(s), p => OnLoadProgress?.Invoke(p));
                Active = this;
            }
            catch { _host.Stop(); throw; }
            throw new InvalidOperationException($"the model couldn't open its picture reader ({ex.Message})");
        }
    }

    /// <summary>
    /// The chat request llama-server gets. Without thinking it carries two switches, because models read different ones:
    /// the chat template's <c>enable_thinking</c> (Qwen and Gemma 4 templates) and a thinking budget of 0 (the engine ends
    /// the thinking itself; gpt-oss ignores the template switch). Never <c>reasoning_effort</c>: some templates raise an
    /// error on a level they don't know.
    /// </summary>
    /// <param name="vision">The engine has the vision file: pictures go along as pictures (otherwise as a short note).</param>
    internal static JsonObject RequestBody(IReadOnlyList<ConversationMessage> history, float repeatPenalty, bool think, bool vision)
    {
        var messages = new JsonArray();
        foreach (var m in ChatPictures.ForModel(history, vision))
            messages.Add(new JsonObject
            {
                ["role"] = m.Role switch { MessageRole.System => "system", MessageRole.User => "user", _ => "assistant" },
                ["content"] = m.Pictures is { Count: > 0 } pictures ? WithPictures(m.Content, pictures) : m.Content,
            });
        var body = new JsonObject
        {
            ["messages"] = messages,
            ["stream"] = true,
            ["cache_prompt"] = true,
            ["repeat_penalty"] = repeatPenalty,
        };
        if (!think)
        {
            body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
            body["thinking_budget_tokens"] = 0;
        }
        return body;

        // The OpenAI form llama-server reads: the words, then each picture as a data URL
        static JsonArray WithPictures(string text, IReadOnlyList<string> pictures)
        {
            var parts = new JsonArray();
            if (text.Length > 0) parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
            foreach (var picture in pictures)
                parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = ChatPictures.DataUrl(picture) } });
            return parts;
        }
    }

    private async Task SendCoreAsync(IReadOnlyList<ConversationMessage> history, bool think, CancellationToken ct)
    {
        var answer = new StringBuilder();
        var thinking = new StringBuilder();
        var lastThinkingPush = DateTime.MinValue;
        try
        {
            if (!_host.IsRunning) throw new InvalidOperationException("The engine isn't running. Choose a model to start it.");

            async Task<HttpResponseMessage> PostAsync(bool withThinking)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, _host.BaseUrl + "/v1/chat/completions")
                {
                    Content = new StringContent(RequestBody(history, _settings.RepeatPenalty, withThinking, _host.ProjectorPath is not null).ToJsonString(), Encoding.UTF8, "application/json"),
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _host.ApiKey);
                return await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            var resp = await PostAsync(think);
            if (!think && !resp.IsSuccessStatusCode)
            {
                // A chat template that refuses the switches: ask again the usual way (slower, but it answers)
                resp.Dispose();
                resp = await PostAsync(true);
            }
            using var owned = resp;
            if (!resp.IsSuccessStatusCode)
            {
                var text = await resp.Content.ReadAsStringAsync(ct);
                throw new InvalidOperationException($"The engine said no ({(int)resp.StatusCode}): {Trim(text)}");
            }

            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            bool thinkingSent = false;
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line.AsSpan(5).Trim().ToString();
                if (data == "[DONE]") break;

                using var doc = JsonDocument.Parse(data);
                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
                if (!choices[0].TryGetProperty("delta", out var delta)) continue;

                if (delta.TryGetProperty("reasoning_content", out var r) && r.ValueKind == JsonValueKind.String)
                {
                    thinking.Append(r.GetString());
                    // Let the thinking pill fill in as the model thinks (a few times a second is plenty).
                    if ((DateTime.UtcNow - lastThinkingPush).TotalMilliseconds > 400)
                    {
                        lastThinkingPush = DateTime.UtcNow;
                        OnThinkingComplete?.Invoke(thinking.ToString());
                    }
                }
                if (delta.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: > 0 } t)
                {
                    if (!thinkingSent && thinking.Length > 0) { OnThinkingComplete?.Invoke(thinking.ToString()); thinkingSent = true; }
                    answer.Append(t);
                    OnToken?.Invoke(t);
                }
            }
            if (thinking.Length > 0) OnThinkingComplete?.Invoke(thinking.ToString());
            OnComplete?.Invoke(answer.ToString().Trim());
        }
        catch (OperationCanceledException) { OnComplete?.Invoke(answer.ToString().Trim()); }
        catch (Exception ex) when (ex is HttpRequestException or IOException && !_host.IsRunning)
        {
            OnError?.Invoke((_host.ExplainFailure() ?? "The engine stopped while replying.") + " Send again to restart it.");
        }
        catch (Exception ex)
        {
            OnError?.Invoke(ex.Message);
        }
    }

    /// <summary>
    /// One short fact list, after the reply. The instruction is one more user turn on <paramref name="history"/>,
    /// with <c>cache_prompt</c> still on, so the engine keeps the conversation and only reads the new turn.
    /// Thinking stays off. A build that refuses the schema is asked once without it. Chat events stay quiet.
    /// </summary>
    public async Task<string?> PullFactsAsync(IReadOnlyList<ConversationMessage> history, string instruction, CancellationToken ct)
    {
        if (!_host.IsRunning || history is null || history.Count == 0 || string.IsNullOrWhiteSpace(instruction))
            return null;
        var messages = new List<ConversationMessage>(history.Count + 1);
        messages.AddRange(history);
        messages.Add(new ConversationMessage(MessageRole.User, instruction));
        bool vision = _host.ProjectorPath is not null;
        try
        {
            var first = await PostFactsAsync(messages, vision, withSchema: true, ct);
            if (first.SchemaRefused)
                first = await PostFactsAsync(messages, vision, withSchema: false, ct);
            return first.Content;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    private readonly record struct FactPost(string? Content, bool SchemaRefused);

    private async Task<FactPost> PostFactsAsync(List<ConversationMessage> messages, bool vision, bool withSchema, CancellationToken ct)
    {
        var body = RequestBody(messages, _settings.RepeatPenalty, think: false, vision);
        body["stream"] = false;
        body["max_tokens"] = FactPull.MaxTokens;
        if (withSchema) body["response_format"] = FactPull.ResponseFormat();
        using var req = new HttpRequestMessage(HttpMethod.Post, _host.BaseUrl + "/v1/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _host.ApiKey);
        using var resp = await Http.SendAsync(req, ct);
        if (withSchema && resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
            return new FactPost(null, true);
        if (!resp.IsSuccessStatusCode) return default;
        return new FactPost(ReadFactContent(await resp.Content.ReadAsStringAsync(ct)), false);
    }

    /// <summary>The answer text of one non-streaming chat response, or null when the body is not that shape.</summary>
    private static string? ReadFactContent(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return null;
            if (!choices[0].TryGetProperty("message", out var message)) return null;
            if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
                return null;
            var value = content.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (JsonException) { return null; }
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;

    private static string FormatSize(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):F1} GB" : $"{bytes / (double)(1L << 20):F0} MB";
}

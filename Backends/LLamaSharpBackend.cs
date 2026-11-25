using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LLama;
using LLama.Abstractions;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Backends;

public class LLamaSharpBackend : ILocalModelBackend
{
    private readonly AppSettings _settings;
    private uint _contextSize = 4096;   // chosen per model load
    private LLamaWeights? _weights;
    private ModelParams?  _lastParams;

    public event Action<string>? OnToken;
    public event Action<string>? OnError;
    public event Action<string>? OnComplete;
    public event Action<string>? OnThinkingComplete;
    public event Action<string>? OnLoadStatus;
#pragma warning disable CS0067 // the native loader gives no progress; the interface needs the event
    public event Action<double>? OnLoadProgress;
#pragma warning restore CS0067

    public bool SupportsModelListing => true;
    public bool SupportsToolCalling  => false;
    public bool IsModelLoaded => _weights is not null;
    public Exception? LastLoadException { get; private set; }
    public bool CpuFallbackActive { get; private set; }

    public LLamaSharpBackend(AppSettings settings) => _settings = settings;

    // Before any LLamaSharp native call: use the NVIDIA card when its CUDA runtime files are around
    // (LLamaSharp on its own only does that when a CUDA toolkit is installed). See ClassicGpu.
    static LLamaSharpBackend() => ClassicGpu.ConfigureChat();

    // ── Model loading ────────────────────────────────────────────────────────

    public async Task LoadModelAsync(string ggufPath, CancellationToken ct = default)
    {
        UnloadModel();
        CpuFallbackActive = false;
        ModelFolders.EnsureComplete(ggufPath);   // a split model with a missing part gets a plain answer
        OnLoadStatus?.Invoke($"Loading {ModelFolders.DisplayName(ggufPath)}…");
        // Conversation memory: automatic asks the engine's fit tool what fits (see ContextPlanner).
        _contextSize = (uint)await ContextPlanner.ChooseAsync(_settings, ggufPath, null, ct);

        ModelParams firstParams;
        if (_settings.GpuModeAuto)
        {
            try
            {
                firstParams = BuildAutoParams(ggufPath);
            }
            catch (Exception ex)
            {
                // e.g. file moved/deleted. The model is already unloaded and the crash flag
                // has not been written yet, so just surface the error like any load failure.
                LastLoadException = ex;
                OnLoadStatus?.Invoke($"Load failed: {ex.Message}");
                OnError?.Invoke($"Failed to load model: {ex.Message}");
                return;
            }
        }
        else
        {
            var gpuLayers = _settings.GpuMode switch
            {
                "CPU"    => 0,
                "Hybrid" => _settings.GpuLayers,
                _        => -1
            };
            firstParams = new ModelParams(ggufPath)
            {
                GpuLayerCount  = gpuLayers,
                ContextSize    = _contextSize,
                FlashAttention = true,
                BatchSize      = 1024,
            };
        }
        _lastParams = firstParams;

        LastLoadException = null;

        // Crash flag: written before the native load, deleted once the process survives it.
        // If the app hard-crashes inside LLamaWeights.LoadFromFile (uncatchable native AV),
        // the file persists and the next startup skips auto-loading this model. Living here
        // means every load path — picker, auto-load, CPU retry, implicit reload — is covered.
        try { File.WriteAllText(AppSettings.LoadFlagPath, ggufPath); } catch { }
        try
        {
            _weights = await Task.Run(() => LLamaWeights.LoadFromFile(_lastParams), ct);
            OnLoadStatus?.Invoke("Ready");
        }
        catch (Exception ex) when (_lastParams.GpuLayerCount != 0 && IsGpuError(ex))
        {
            // GPU/CUDA/OOM — retry silently on CPU before surfacing an error
            OnLoadStatus?.Invoke("GPU load failed, retrying on CPU…");
            _lastParams = new ModelParams(ggufPath)
            {
                GpuLayerCount  = 0,
                ContextSize    = _contextSize,
                FlashAttention = true,
                BatchSize      = 1024,
            };
            try
            {
                _weights = await Task.Run(() => LLamaWeights.LoadFromFile(_lastParams), ct);
                CpuFallbackActive = true;
                OnLoadStatus?.Invoke("Running on CPU (GPU unavailable)");
            }
            catch (Exception retryEx)
            {
                LastLoadException = retryEx;
                UnloadModel();
                OnLoadStatus?.Invoke($"Load failed: {retryEx.Message}");
                OnError?.Invoke($"Failed to load model: {retryEx.Message}");
            }
        }
        catch (Exception ex)
        {
            LastLoadException = ex;
            UnloadModel();
            OnLoadStatus?.Invoke($"Load failed: {ex.Message}");
            OnError?.Invoke($"Failed to load model: {ex.Message}");
        }
        finally
        {
            try { File.Delete(AppSettings.LoadFlagPath); } catch { }
        }
    }

    // ── Auto GPU detection ────────────────────────────────────────────────────

    private ModelParams BuildAutoParams(string ggufPath)
    {
        // CUDA-only build: use NVIDIA GPUs in nvidia-smi order so list positions are CUDA device indices
        var gpus      = GpuInfo.CudaGpus;
        long fileSize = new FileInfo(ggufPath).Length;
        long needed   = (long)(fileSize * 1.15); // 15% overhead for KV cache / activations

        // Read exact layer count from GGUF header — fast, only reads the header section
        var meta       = GgufReader.Read(ggufPath);
        int blockCount = meta?.BlockCount ?? EstimateBlockCount(fileSize);

        if (gpus.Count == 0)
        {
            // No discrete GPU
            OnLoadStatus?.Invoke("Auto: CPU only (no discrete GPU detected)");
            return new ModelParams(ggufPath)
            {
                GpuLayerCount  = 0,
                ContextSize    = _contextSize,
                FlashAttention = true,
                BatchSize      = 1024,
            };
        }

        long bestSingle     = 0;
        int  bestGpuIndex   = 0;
        long totalVram      = 0;
        for (int i = 0; i < gpus.Count; i++)
        {
            totalVram += gpus[i].VramBytes;
            if (gpus[i].VramBytes > bestSingle)
            {
                bestSingle   = gpus[i].VramBytes;
                bestGpuIndex = i;
            }
        }

        if (bestSingle >= needed)
        {
            // Full GPU on best single card
            string hint = $"Auto: Full GPU · {gpus[bestGpuIndex].Name} · {bestSingle / 1_073_741_824.0:F1} GB VRAM";
            OnLoadStatus?.Invoke($"{hint} — Loading…");
            return new ModelParams(ggufPath)
            {
                GpuLayerCount  = -1, // all layers
                MainGpu        = bestGpuIndex,
                ContextSize    = _contextSize,
                FlashAttention = true,
                BatchSize      = 1024,
            };
        }

        if (gpus.Count > 1 && totalVram >= needed)
        {
            // Multi-GPU layer split — proportional to each GPU's VRAM
            var splits = new float[gpus.Count];
            for (int i = 0; i < gpus.Count; i++)
                splits[i] = (float)(gpus[i].VramBytes / 1_073_741_824.0);
            OnLoadStatus?.Invoke($"Auto: Multi-GPU split across {gpus.Count} GPUs ({totalVram / 1_073_741_824.0:F1} GB total) — Loading…");
            return new ModelParams(ggufPath)
            {
                GpuLayerCount  = -1,
                SplitMode      = GPUSplitMode.Layer,
                TensorSplits   = new TensorSplitsCollection(splits),
                ContextSize    = _contextSize,
                FlashAttention = true,
                BatchSize      = 1024,
            };
        }

        double fillRatio = (double)bestSingle / needed;
        if (fillRatio >= 0.25)
        {
            // Hybrid: estimate how many layers fit in VRAM proportionally
            int layersOnGpu = Math.Max(1, (int)(blockCount * fillRatio));
            layersOnGpu = Math.Min(layersOnGpu, blockCount - 1); // keep at least 1 layer on CPU
            OnLoadStatus?.Invoke($"Auto: Hybrid · {layersOnGpu}/{blockCount} layers on {gpus[bestGpuIndex].Name} — Loading…");
            return new ModelParams(ggufPath)
            {
                GpuLayerCount  = layersOnGpu,
                MainGpu        = bestGpuIndex,
                ContextSize    = _contextSize,
                FlashAttention = true,
                BatchSize      = 1024,
            };
        }

        // Less than 25% of model fits — not worth the GPU overhead
        OnLoadStatus?.Invoke($"Auto: CPU only · model too large for {gpus[bestGpuIndex].Name} ({bestSingle / 1_073_741_824.0:F1} GB)");
        return new ModelParams(ggufPath)
        {
            GpuLayerCount  = 0,
            ContextSize    = _contextSize,
            FlashAttention = true,
                BatchSize      = 1024,
        };
    }

    // Rough block count estimate when GGUF header can't be read (file-size heuristic)
    private static int EstimateBlockCount(long fileSize) => fileSize switch
    {
        < 2_000_000_000L  => 22,  // ~1B model
        < 5_000_000_000L  => 32,  // ~3–4B model
        < 8_000_000_000L  => 32,  // ~7B model
        < 15_000_000_000L => 40,  // ~13B model
        < 30_000_000_000L => 60,  // ~30B model
        _                 => 80,  // ~70B+
    };

    private static bool IsGpuError(Exception ex)
    {
        var msg = ex.Message + ex.ToString();
        return msg.Contains("CUDA",       StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("GPU",        StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("out of mem", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("cudaMalloc", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("ggml_cuda",  StringComparison.OrdinalIgnoreCase);
    }

    // No-op: conversation state now lives in ChatService history passed to SendAsync
    public void StartNewSession(string systemPrompt) { }

    public void UnloadModel()
    {
        _weights?.Dispose();
        _weights = null;
        _lastParams = null;
    }

    // ── GBNF helpers (called by GbnfAgentRunner) ─────────────────────────────

    /// <summary>Builds a prompt string from history using the model's chat template.</summary>
    public string BuildPrompt(IReadOnlyList<ConversationMessage> history)
    {
        if (_weights is null) return "";
        try
        {
            var template = new LLamaTemplate(_weights, strict: false);
            foreach (var msg in history)
            {
                var role = msg.Role switch
                {
                    MessageRole.System    => "system",
                    MessageRole.Assistant => "assistant",
                    _                     => "user"
                };
                template.Add(role, msg.Content);
            }
            template.AddAssistant = true;
            return Encoding.UTF8.GetString(template.Apply());
        }
        catch
        {
            return BuildChatMLFallback(history);
        }
    }

    /// <summary>Single-shot inference. Returns the full output string.</summary>
    public async Task<string> CompleteAsync(string prompt, CancellationToken ct, int maxTokens = 2048)
    {
        if (_weights is null || _lastParams is null)
            throw new InvalidOperationException("No model loaded.");

        var executor    = new StatelessExecutor(_weights, _lastParams);
        var inferParams = new InferenceParams
        {
            MaxTokens        = maxTokens,
            AntiPrompts      = ["<|im_end|>", "<end_of_turn>", "</s>", "<|eot_id|>",
                                "<|endoftext|>", "<|end|>", "[/INST]"],
            SamplingPipeline = new DefaultSamplingPipeline
            {
                RepeatPenalty = _settings.RepeatPenalty,
                PenaltyCount  = 64,
            }
        };

        var sb = new StringBuilder();
        try
        {
            await foreach (var token in executor.InferAsync(prompt, inferParams, ct))
                sb.Append(FilterToken(token));
        }
        finally
        {
            executor.Context.Dispose();
        }

        return sb.ToString().Trim();
    }

    // ── ILLMBackend ──────────────────────────────────────────────────────────

    public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        var models = ModelFolders.FindModels(_settings)
            .Select(f =>
            {
                var size = ModelFolders.ModelSize(f);
                return new ModelInfo(
                    Id:          f,
                    DisplayName: ModelFolders.DisplayName(f),
                    SizeLabel:   FormatFileSize(size),
                    Backend:     BackendType.LLamaSharp,
                    SizeBytes:   size);
            })
            .ToList();

        return Task.FromResult<IReadOnlyList<ModelInfo>>(models);
    }

    public async Task SendAsync(IReadOnlyList<ConversationMessage> history, CancellationToken ct)
    {
        if (_weights is null || _lastParams is null)
        {
            OnError?.Invoke("No model loaded. Select a model and wait for it to load.");
            return;
        }

        string prompt;
        try
        {
            // Use the model's embedded jinja chat template (from the GGUF metadata).
            // strict: false means fall back to a default ChatML template if none is found.
            var template = new LLamaTemplate(_weights, strict: false);
            foreach (var msg in history)
            {
                var role = msg.Role switch
                {
                    MessageRole.System    => "system",
                    MessageRole.Assistant => "assistant",
                    _                     => "user"
                };
                template.Add(role, msg.Content);
            }
            template.AddAssistant = true;
            prompt = Encoding.UTF8.GetString(template.Apply());
        }
        catch
        {
            // Model has an unsupported or complex Jinja template that llama.cpp can't execute.
            // Fall back to ChatML, which most modern fine-tunes accept.
            prompt = BuildChatMLFallback(history);
        }

        // StatelessExecutor creates a fresh context per call — no accumulated state.
        // This is slower for long conversations but never gets into a degenerate state.
        var executor = new StatelessExecutor(_weights, _lastParams);

        // Room to write: whatever the conversation memory has left after the prompt, like the built-in
        // engine. A fixed 2,048 cut thinking models off mid-thought with no answer at all.
        int promptTokens = 0;
        try { promptTokens = _weights.Tokenize(prompt, true, true, Encoding.UTF8).Length; } catch { }
        int contextSize = (int)(_lastParams.ContextSize ?? (uint)Math.Max(2048, _settings.ContextSize));
        int room = Math.Max(512, contextSize - promptTokens - 8);

        var inferParams = new InferenceParams
        {
            MaxTokens   = room,
            AntiPrompts = ["<|im_end|>", "<end_of_turn>", "</s>", "<|eot_id|>",
                           "<|endoftext|>", "<|end|>", "[/INST]"],
            SamplingPipeline = new DefaultSamplingPipeline
            {
                RepeatPenalty = _settings.RepeatPenalty,
                PenaltyCount  = 64,
            }
        };

        var raw              = new StringBuilder();
        var thinking         = new StringBuilder();
        var loopBuf          = new StringBuilder();
        int loopTokenCount   = 0;
        // Some chat templates open the thinking block themselves at the end of the prompt.
        var preOpened        = OpenTags.FirstOrDefault(t => prompt.TrimEnd().EndsWith(t, StringComparison.Ordinal));
        bool inThink         = preOpened is not null;
        bool responseStarted = false;
        var thinkClock       = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // Reply text: shown as it comes, watched for a model repeating itself. True = stop.
            bool EmitReply(string part)
            {
                var clean = FilterToken(part);
                if (string.IsNullOrEmpty(clean)) return false;
                responseStarted = true;
                loopBuf.Append(clean);
                OnToken?.Invoke(clean);
                // Loop check every 30 pieces, on the recent part only (not a copy of the whole reply).
                if (++loopTokenCount % 30 == 0 && IsLooping(RecentText(loopBuf, 4000)))
                {
                    OnToken?.Invoke("\n\n*(Auto-stopped: the model was repeating itself.)*");
                    return true;
                }
                return false;
            }

            // Show the thinking as it grows (like the built-in engine), so a long think doesn't look stuck.
            void ShowThinkingSoFar()
            {
                if (thinkClock.ElapsedMilliseconds <= 400) return;
                thinkClock.Restart();
                var sofar = ThoughtText(thinking.ToString());
                if (sofar.Length > 0) OnThinkingComplete?.Invoke(sofar);
            }

            // Splits text around thinking tags (<think> for most models, <|channel> for Gemma 4). True = stop.
            bool HandleText(string text)
            {
                while (text.Length > 0)
                {
                    if (!inThink)
                    {
                        int open = FindTag(text, OpenTags, out int len);
                        if (EmitReply(open < 0 ? text : text[..open])) return true;
                        if (open < 0) return false;
                        inThink = true;
                        thinking.Clear();
                        text = text[(open + len)..];
                    }
                    else
                    {
                        int close = FindTag(text, CloseTags, out int len);
                        if (close < 0)
                        {
                            thinking.Append(text);
                            ShowThinkingSoFar();
                            return false;
                        }
                        thinking.Append(text[..close]);
                        inThink = false;
                        var thinkText = ThoughtText(thinking.ToString());
                        thinking.Clear();
                        if (thinkText.Length > 0) OnThinkingComplete?.Invoke(thinkText);
                        else if (responseStarted) return true;   // empty think block after the reply = looping, stop cleanly
                        text = text[(close + len)..];
                    }
                }
                return false;
            }

            string pending = "";
            bool stop = false;
            await foreach (var piece in executor.InferAsync(prompt, inferParams, ct))
            {
                raw.Append(piece);
                // A tag can arrive split over two pieces ("<th" + "ink>"): hold back a possible half tag
                // until the next piece shows what it is.
                var text = pending + piece;
                int hold = PartialTagLength(text);
                pending = hold > 0 ? text[^hold..] : "";
                if (hold > 0) text = text[..^hold];
                if (stop = HandleText(text)) break;
            }
            if (!stop && pending.Length > 0) HandleText(pending);
            if (inThink && !responseStarted && !ct.IsCancellationRequested)
            {
                // Out of room while still thinking: show the thinking and say what happened,
                // instead of an empty reply that looks like a failure.
                var thought = thinking.ToString().Trim();
                if (thought.Length > 0) OnThinkingComplete?.Invoke(thought);
                var note = "*(I was still thinking when I ran out of room, so there's no answer yet. Try again, or give me more " +
                           "memory in Settings > Chat > Memory for a conversation.)*";
                OnToken?.Invoke(note);
                OnComplete?.Invoke(note);
                return;
            }
            OnComplete?.Invoke(CleanResponse(preOpened + raw));
        }
        catch (OperationCanceledException)
        {
            OnComplete?.Invoke(CleanResponse(preOpened + raw));
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"Inference error: {ex.Message}");
        }
        finally
        {
            executor.Context.Dispose();
        }
    }

    // ── Loop detection ────────────────────────────────────────────────────────

    /// <summary>The last <paramref name="max"/> characters, without copying the whole reply each time.</summary>
    private static string RecentText(StringBuilder sb, int max) =>
        sb.Length <= max ? sb.ToString() : sb.ToString(sb.Length - max, max);

    private static readonly string[] OpenTags  = ["<think>", "<|channel>"];
    private static readonly string[] CloseTags = ["</think>", "<channel|>"];

    /// <summary>Where the first of <paramref name="tags"/> starts in <paramref name="text"/>, or -1.</summary>
    private static int FindTag(string text, string[] tags, out int length)
    {
        int best = -1; length = 0;
        foreach (var tag in tags)
        {
            int i = text.IndexOf(tag, StringComparison.Ordinal);
            if (i >= 0 && (best < 0 || i < best)) { best = i; length = tag.Length; }
        }
        return best;
    }

    /// <summary>Thinking text without Gemma 4's leading channel name ("thought").</summary>
    private static string ThoughtText(string raw)
    {
        var t = raw.TrimStart();
        if (t.StartsWith("thought", StringComparison.OrdinalIgnoreCase)) t = t[7..];
        return t.Trim();
    }

    /// <summary>How many characters at the end of <paramref name="text"/> could be the start of a thinking tag.</summary>
    internal static int PartialTagLength(string text)
    {
        int best = 0;
        foreach (var tag in OpenTags.Concat(CloseTags))
            for (int k = Math.Min(tag.Length - 1, text.Length); k > best; k--)
                if (text.EndsWith(tag[..k], StringComparison.Ordinal)) { best = k; break; }
        return best;
    }

    private static bool IsLooping(string text)
    {
        const int NeedleLen = 50;
        if (text.Length < NeedleLen * 3) return false; // need 150+ chars to have meaningful signal
        var needle   = text[^NeedleLen..];
        var searchIn = text[..^NeedleLen];
        int count = 0, pos = 0;
        while ((pos = searchIn.IndexOf(needle, pos, StringComparison.Ordinal)) >= 0)
        {
            if (++count >= 2) return true;
            pos++;
        }
        return false;
    }

    // ── Token filtering ───────────────────────────────────────────────────────

    private static readonly Regex _specialTokenRx =
        new(@"<\|[^>]*\|?>|<[^<>]*\|>|<(start|end)_of_turn>", RegexOptions.Compiled);

    private static string FilterToken(string token)
        => _specialTokenRx.Replace(token, "");

    private static readonly Regex _prefixRx  = new(@"^\s*[Aa]ssistant\s*:\s*", RegexOptions.Compiled);
    private static readonly Regex _suffixRx  = new(@"\n+[Uu]ser\s*:?\s*$",     RegexOptions.Compiled);
    private static readonly Regex _thinkRx   = new(
        @"<think>[\s\S]*?</think>\s*|<\|channel>[\s\S]*?<channel\|>\s*",
        RegexOptions.Compiled);
    // Unclosed block (stopped or token-capped mid-think): strip from the opener to the end
    private static readonly Regex _unclosedThinkRx = new(
        @"<think>[\s\S]*$|<\|channel>[\s\S]*$", RegexOptions.Compiled);
    private static readonly Regex _strayCloseRx = new(@"</think>\s*|<channel\|>\s*", RegexOptions.Compiled);
    private static readonly Regex _metricRx  = new(@"\|\d+\.\d+\|", RegexOptions.Compiled);

    private static string CleanResponse(string text)
    {
        text = _thinkRx.Replace(text, "");
        text = _unclosedThinkRx.Replace(text, "");
        text = _strayCloseRx.Replace(text, "");   // a closing tag with no opener (seen with Gemma 4)
        text = _metricRx.Replace(text, "");
        text = _prefixRx.Replace(text, "");
        text = _suffixRx.Replace(text, "");
        return text.Trim();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string BuildChatMLFallback(IReadOnlyList<ConversationMessage> history)
    {
        var sb = new StringBuilder();
        foreach (var msg in history)
        {
            var role = msg.Role switch
            {
                MessageRole.System    => "system",
                MessageRole.Assistant => "assistant",
                _                     => "user"
            };
            sb.Append($"<|im_start|>{role}\n{msg.Content}<|im_end|>\n");
        }
        sb.Append("<|im_start|>assistant\n");
        return sb.ToString();
    }

    // Same units as Windows Explorer and the built-in engine's list (1 GB = 1024 MB).
    private static string FormatFileSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F1} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F0} MB",
        _           => $"{bytes / 1024.0:F0} KB"
    };

    public void Dispose() => UnloadModel();
}

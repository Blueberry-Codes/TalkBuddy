using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TalkBuddy.Backends;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Views;

// Pictures in the chat: "/picture a fox asleep in the snow" paints right in the conversation with the
// picture model the Lightbox last used (and its helper files), shows a live preview while it paints,
// and keeps the finished picture in the chat (saved next to the Lightbox's pictures, so it also shows
// up in the Lightbox album). It behaves like a reply: Stop works, chat waits, Retry repaints.
public partial class MainWindow
{
    /// <summary>Chat's own picture service, so painting here never changes the Lightbox's choices.</summary>
    private ImageGenService? _chatPictures;
    /// <summary>True while a /picture is being painted (its engine must not be released meanwhile).</summary>
    private bool _chatPainting;

    private static readonly Regex PictureCommand = new(@"^/(?:picture|pic|paint|draw)\b\s*(?<what>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>True for "/picture ..." (also /pic, /paint, /draw); <paramref name="description"/> is the rest.</summary>
    internal static bool IsPictureCommand(string text, out string description)
    {
        var m = PictureCommand.Match(text.Trim());
        description = m.Success ? m.Groups["what"].Value.Trim() : "";
        return m.Success;
    }

    private string? ChatPictureModelPath()
    {
        if (string.IsNullOrEmpty(_settings.LastImageModelName)) return null;
        var path = string.IsNullOrEmpty(_settings.ImageModelsFolder)
            ? _settings.LastImageModelName
            : Path.Combine(_settings.ImageModelsFolder, _settings.LastImageModelName);
        return File.Exists(path) ? path : null;
    }

    private string ChatPicturesFolder => string.IsNullOrEmpty(_settings.GenerationsFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Generations")
        : _settings.GenerationsFolder;

    private async void PaintInChat(string typed, string description, bool replaceLastExchange, bool fromComposer)
    {
        if (!ModelIsFree || Documents.IsBusy) { SetStatus("Wait for the current reply or picture to finish, then try again."); return; }
        if (description.Length == 0)
        {
            SetStatus("Describe the picture after /picture, for example: /picture a fox asleep in fresh snow at dawn");
            return;
        }
        var modelPath = ChatPictureModelPath();
        if (modelPath is null)
        {
            SetStatus("Pick a picture model in the Lightbox first (\"Pictures\", or /lightbox), then /picture paints here.");
            return;
        }

        if (replaceLastExchange)
        {
            _chat.RemoveLastExchange();
            while (_bobbles.Count > 0)
            {
                var last = _bobbles[^1]; _bobbles.RemoveAt(_bobbles.Count - 1);
                if (last.IsUser) break;
            }
        }
        HoldFactCandidate(null);
        if (fromComposer) InputBox.Clear();
        _chat.AddUserMessage(typed);
        _bobbles.Add(new ChatBubbleVM { Role = MessageRole.User, Content = typed, Arrives = true });
        await PaintReplyAsync(modelPath, description, writer: null);
    }

    /// <summary>
    /// Paints a picture as the chat's reply: after a /picture message, or after a reply in which the soul chose to paint
    /// (<paramref name="writer"/> is then the soul's name: it wrote the description itself, so it isn't rewritten again).
    /// </summary>
    private async Task PaintReplyAsync(string modelPath, string description, string? writer)
    {
        _isIdle = false; _userScrolled = false; _wasStopped = false;
        var bubble = new ChatBubbleVM { Role = MessageRole.Assistant, IsStreaming = true, Arrives = true, ProgressText = "Getting the brushes ready…" };
        _bobbles.Add(bubble);
        SetSendingState(true);
        SetStatus("Painting…");
        SaveChatTurn();
        ScrollToBottom();

        var cancellation = new CancellationTokenSource();
        _cts = cancellation;
        var ct = cancellation.Token;

        var service = _chatPictures ??= new ImageGenService { EngineIdleReleaseSeconds = 120 };
        _chatPainting = true;
        void OnProgress(int step, int total) => Dispatcher.UIThread.Post(() =>
        {
            if (total > 0) bubble.ProgressText = $"Painting… step {step} of {total}";
        });
        void OnStage(string line) => Dispatcher.UIThread.Post(() =>
        {
            if (!line.StartsWith("Painting", StringComparison.Ordinal)) bubble.ProgressText = line;
        });
        void OnPreview(byte[] png) => Dispatcher.UIThread.Post(() =>
        {
            if (!bubble.IsStreaming) return;
            try { var old = bubble.Picture; bubble.Picture = new Bitmap(new MemoryStream(png)); old?.Dispose(); } catch { }
        });
        service.ProgressUpdated += OnProgress;
        service.StageChanged += OnStage;
        service.PreviewReady += OnPreview;

        string? failure = null;
        string? savedPath = null;
        Bitmap? finished = null;
        string paintWith = description;      // what the picture model is given
        string? describedBy = null;          // who rewrote it, for the caption
        bool pausedChat = false;
        try
        {
            // The Lightbox's own engine steps aside (it isn't busy: ModelIsFree says so).
            _imgGen?.ReleaseEngine();
            service.ConfigureFromSettings(_settings, modelPath);
            // With the prompt style the person chose for this model in the Lightbox (tags or words)
            var arch = PromptStyles.Apply(service.InspectModel(modelPath), Path.GetFileName(modelPath), _settings);
            var style = arch.Style;

            // 1. Prompt enhancement (Settings > Pictures). It needs the chat model, so it runs before any pause.
            // A description the soul wrote while chatting is already its own: only its length is fitted to the picture model
            // (or, for a tag style model, its tags are tidied and the quality words put first).
            if (writer is not null)
            {
                int words = PictureWordLimit(arch);
                if (style.UsesTags) paintWith = PromptStyles.CleanTags(description, style, PromptStyles.TagLimit(arch)) ?? style.WithQualityWords(description);
                else if (words < LongPictureWords) paintWith = FitWords(description, words);
            }
            else if (_settings.PictureEnhancement is "Soul" or "Professional" && _modelLoaded && _backend is { } chatBackend)
            {
                bool bySoul = _settings.PictureEnhancement == "Soul";
                var soulName = _souls.Active?.Name is { Length: > 0 } n ? n : "Your soul";
                bubble.ProgressText = style.UsesTags ? (bySoul ? $"{soulName} is choosing the tags…" : "Writing the tags…")
                    : bySoul ? $"{soulName} is describing the picture…" : "Writing a detailed description…";
                var better = await EnhancePictureDescriptionAsync(chatBackend, description, bySoul, arch, ct);
                if (!string.IsNullOrWhiteSpace(better))
                {
                    paintWith = better;
                    describedBy = style.UsesTags ? (bySoul ? $"{soulName}'s tags" : "Tags") : bySoul ? $"{soulName}'s description" : "Detailed description";
                }
            }
            // A tag style model paints best with its quality words first, also from the person's own words
            if (style.UsesTags && describedBy is null && writer is null) paintWith = style.WithQualityWords(paintWith);
            ct.ThrowIfCancellationRequested();

            // 2. Load balancing: pause the chat model if both won't fit (or Low VRAM is on, or Settings say so).
            var decision = PictureMemory.ShouldPauseChat(_settings, service.EstimatedNeedBytes(modelPath),
                _settings.LastModelPath, _backend is ILocalModelBackend { IsModelLoaded: true });
            if (decision.Pause && _backend is ILocalModelBackend local)
            {
                bubble.ProgressText = "Pausing the chat model to make room…";
                SetStatus($"The chat model pauses while painting: {decision.Reason}. It comes back right after.");
                await Task.Run(local.UnloadModel);
                _modelLoaded = false;
                pausedChat = true;
            }

            var recipe = ImageRecipes.For(arch, Path.GetFileName(modelPath));
            int side = recipe?.LongSide ?? Math.Max(_settings.ImageWidth, _settings.ImageHeight);
            var p = new ImageGenParams(paintWith,
                NegativePrompt: style.Negative,
                Width: recipe is not null ? side : _settings.ImageWidth,
                Height: recipe is not null ? side : _settings.ImageHeight,
                Steps: recipe?.Steps ?? _settings.ImageSteps,
                CfgScale: recipe?.Cfg ?? _settings.ImageCfgScale,
                SamplerName: recipe?.Sampler ?? _settings.ImageSampler,
                Seed: -1,
                UseKarras: recipe?.Karras ?? _settings.ImageKarras);

            if (service.NeedsLoad(modelPath))
            {
                bubble.ProgressText = $"Loading {Path.GetFileNameWithoutExtension(modelPath)}…";
                await service.LoadModelAsync(modelPath, ct);
            }
            finished = await service.GenerateAsync(p, ct);
            savedPath = await Task.Run(() =>
            {
                Directory.CreateDirectory(ChatPicturesFolder);
                var slug = Regex.Replace(description.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
                if (slug.Length > 40) slug = slug[..40].TrimEnd('_');
                var path = Path.Combine(ChatPicturesFolder, $"talkbuddy_{DateTime.Now:yyyyMMdd_HHmmss}_{slug}.png");
                finished.Save(path, PngBitmapEncoderOptions.Default);
                // The recipe beside it, as the Lightbox writes: the album brings these words back, and the Video Studio
                // knows what a start picture shows
                ImageGenWindow.WriteRecipe(path, new ImageGenWindow.PictureRecipe(paintWith, style.Negative, Path.GetFileName(modelPath), -1,
                    p.Width, p.Height, p.Steps, (float)p.CfgScale, p.SamplerName, "Chat", null, DateTime.Now));
                return path;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            service.ProgressUpdated -= OnProgress;
            service.StageChanged -= OnStage;
            service.PreviewReady -= OnPreview;
        }

        _chatPainting = false;
        if (ReferenceEquals(_cts, cancellation)) _cts = null;
        cancellation.Dispose();
        var stopped = _wasStopped || ct.IsCancellationRequested;
        _wasStopped = false;
        bubble.IsStreaming = false;
        if (savedPath is not null && finished is not null)
        {
            var old = bubble.Picture;
            bubble.Picture = finished;
            if (!ReferenceEquals(old, finished)) old?.Dispose();
            bubble.ImagePath = savedPath;
            bubble.Content = describedBy is null ? $"*{(writer is null && paintWith == description ? description : paintWith)}*" : $"*{description}*\n\n{describedBy}: {paintWith}";
            _chat.AddPictureMessage(bubble.Content, savedPath);
        }
        else
        {
            var message = stopped
                ? "Stopped before the picture was finished. You can retry."
                : $"Couldn't paint this: {failure ?? "the engine finished without a picture"}. Use \"try again\" below your message.";
            var preview = bubble.Picture; bubble.Picture = null; preview?.Dispose();
            bubble.FailureMessage = message;
            bubble.IsStopped = stopped;
            _chat.AddAssistantMessage("", stopped, message);
        }
        _deferFactOffer = true;
        try
        {
            _isIdle = true;
            SetSendingState(false);
            SaveChatTurn();
            SelectCurrentInSidebar(); ScrollToBottom();
            if (savedPath is not null) SetStatus($"Painted with {Path.GetFileNameWithoutExtension(modelPath)}. Click the picture to open it; it's also in the Lightbox album.");
            if (pausedChat)
            {
                // Hand the card back: stop the picture engine first, then bring the chat model back.
                service.ReleaseEngine();
                await ResumeChatModelAsync();
            }
            if (savedPath is null && !stopped) EndHandsFree(null);
            else ContinueHandsFree();   // hands-free: the next turn, once the chat model is back
        }
        finally
        {
            _deferFactOffer = false;
            FlushFactOffer();
        }
    }

    // Words that ask for a picture. Without the file tools on, the painting tool is offered only when a message uses one,
    // so everyday chat never carries a tool list (small models get tool-happy, and every turn would read the tool's text)
    private static readonly Regex AsksForPicture = new(
        @"\b(draw|drew|drawing|paint|painting|picture|pic|image|illustrat\w*|sketch\w*|portrait|doodle|artwork|poster|wallpaper)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when a message asks for a picture in words the painting tool listens for.</summary>
    internal static bool SoundsLikeAPictureRequest(string text) => AsksForPicture.IsMatch(text);

    /// <summary>
    /// How many words the soul's painting description may have this turn, or 0 when it can't paint now: Settings allow it,
    /// a picture model is set up (the Lightbox's last one, as for /picture), the chat engine talks with tools (built-in,
    /// Ollama, llama.cpp server) and the model takes tools.
    /// </summary>
    private async Task<(int Words, bool Tags)> PaintOfferAsync(string text, bool fileToolsOn, CancellationToken ct)
    {
        if (!_settings.SoulCanPaint || !_agentRunner.ServerCanRun || _backend is not { } backend) return (0, false);
        if (ChatPictureModelPath() is not { } pictureModel) return (0, false);
        if (!fileToolsOn && !SoundsLikeAPictureRequest(text)) return (0, false);
        if (!await backend.TakesToolsAsync(ct)) return (0, false);
        try
        {
            var arch = PromptStyles.Apply(ModelInspector.Inspect(pictureModel), Path.GetFileName(pictureModel), _settings);
            return arch.Style.UsesTags ? (PromptStyles.TagLimit(arch), true) : (PictureWordLimit(arch), false);
        }
        catch { return (LongPictureWords, false); }
    }

    /// <summary>Checks take the soul's painting request here instead of painting (no picture engine in a check).</summary>
    internal Action<string>? PaintForChecks { get; set; }

    /// <summary>The soul's reply asked to paint: the picture follows it, painted from the soul's own description.</summary>
    private async void StartSoulPainting(string description)
    {
        if (PaintForChecks is { } check) { check(description); return; }
        if (ChatPictureModelPath() is not { } modelPath)
        {
            // The picture model went away during the reply: say so, and don't leave a hands-free conversation waiting
            SetStatus("The picture model isn't there any more, so nothing was painted. Pick one in the Lightbox.");
            EndHandsFree(null);
            return;
        }
        var soul = _souls.Active?.Name is { Length: > 0 } n ? n : "Your soul";
        try { await PaintReplyAsync(modelPath, description, soul); }
        catch (Exception ex) { SetStatus("Couldn't paint the picture: " + ex.Message); }
    }

    /// <summary>Reloads the chat model after a picture paused it, keeping the conversation as it is.</summary>
    private async Task ResumeChatModelAsync()
    {
        var model = _models.Models.FirstOrDefault(m => m.Id == _settings.LastModelPath) ?? _models.Active;
        if (model is null) return;
        await LoadModelAsync(model, preserveConversation: true);
    }

    internal const int ShortPictureWords = 50, LongPictureWords = 80;

    /// <summary>
    /// How long a picture's description may be. Classic Stable Diffusion 1.5 and SDXL checkpoints read words with CLIP,
    /// which takes about 75 word pieces (roughly 50 words) at a time; the engine reads longer prompts in chunks, but
    /// words past the first chunk count for less. FLUX, SD3, Z-Image, Qwen-Image and FLUX.2 read with T5 or a language
    /// model and take far more, also when packed into one all-in-one file (<see cref="ModelArchInfo.ClipOnly"/> tells them apart).
    /// </summary>
    internal static int PictureWordLimit(ModelArchInfo arch) =>
        arch.Arch == ModelArch.AllInOne && arch.ClipOnly ? ShortPictureWords : LongPictureWords;

    /// <summary>The /picture brief: the soul's own prompt with an artist's brief after it, or a neutral writer.</summary>
    internal static string PictureInstruction(bool bySoul, string? soulPrompt, int words)
    {
        // CLIP weighs the first words most, so the short brief puts what matters at the front
        var first = words < LongPictureWords ? " Put the most important things first." : "";
        return bySoul
            ? ((soulPrompt ?? "").Trim() + "\n\n" +
               "Someone asked you to paint a picture. Write the description you would give an artist, in your own voice and taste, " +
               $"so the picture feels like yours. Describe the subject, setting, light, colours and mood in one paragraph of at most {words} words." +
               first + " Keep everything they asked for. Reply with the description only: no greeting, no explanation, no lists.").Trim()
            : "You write descriptions for an image generation model. Rewrite the person's request as one clear, detailed description: " +
              "main subject, setting, composition, lighting, colours, style and mood. Keep everything they asked for and add nothing that " +
              $"contradicts it. One paragraph of at most {words} words, no lists." + first + " Reply with the description only.";
    }

    /// <summary>
    /// The brief for a tag style model (Pony, Illustrious, NoobAI, Anima...): Danbooru-style tags in the order those models
    /// were trained on, without quality words (<see cref="PromptStyles.CleanTags"/> puts the model's own first) and without
    /// brackets, braces or weights (braces mean nothing to any of them; weights are the person's to add).
    /// </summary>
    internal static string TagInstruction(bool bySoul, string? soulPrompt, int tags)
    {
        const string rules =
            "one line of comma-separated tags: lowercase, one to four words each, spaces instead of underscores. Start with who or " +
            "what is in the picture (1girl, 1boy, 2girls, 1other, or no humans for animals, things and places), then the main " +
            "subject and how it looks (hair, eyes, clothes, colours), then pose and expression, then the setting, then light, " +
            "framing and art style. ";
        var count = $"At most {tags} tags. No sentences, no numbering, no brackets, braces or weights, and no quality words " +
                    "such as masterpiece or score_9: those are added for you.";
        return bySoul
            ? ((soulPrompt ?? "").Trim() + "\n\n" +
               "Someone asked you to paint a picture. The picture model reads Danbooru-style tags, not sentences, so write the " +
               "picture you would paint as " + rules + "Choose the details in your own taste, and keep everything they asked for. " +
               count + " Reply with the tags only.").Trim()
            : "You write prompts for an image generation model trained on Danbooru-style tags, not sentences. Turn the person's " +
              "request into " + rules + "Keep everything they asked for and add nothing that contradicts it. " + count +
              " Reply with the tags only.";
    }

    /// <summary>
    /// Prompt enhancement for /picture: the soul (its own system prompt plus a short brief, so results vary with
    /// its personality) or a neutral prompt writer (the same for every soul), at the length the picture model
    /// reads well (<see cref="PictureWordLimit"/>), or as tags for a tag style model (<see cref="PromptStyles"/>).
    /// Null when it fails or takes too long; the picture then uses the person's own words.
    /// </summary>
    private async Task<string?> EnhancePictureDescriptionAsync(ILLMBackend backend, string description, bool bySoul, ModelArchInfo arch, CancellationToken ct)
    {
        var style = arch.Style;
        if (style.UsesTags)
        {
            int tags = PromptStyles.TagLimit(arch);
            return await WriteDescriptionAsync(backend, TagInstruction(bySoul, _souls.Active?.SystemPrompt, tags), $"Picture to paint: {description}",
                DescriptionPatience.Usual, text => PromptStyles.CleanTags(text, style, tags), ct);
        }
        int words = PictureWordLimit(arch);
        var written = await WriteDescriptionAsync(backend, PictureInstruction(bySoul, _souls.Active?.SystemPrompt, words), $"Picture to paint: {description}", ct);
        // Without thinking first, models count words loosely (a talkative soul wrote 66 for 50); only the short limit
        // matters to the picture model, so only it is enforced
        return written is not null && words < LongPictureWords ? FitWords(written, words) : written;
    }

    /// <summary>
    /// Shortens a description to about <paramref name="words"/> words: whole sentences while they fit (a tenth over is
    /// fine, models and readers both count roughly), or one long sentence cut at a comma near the limit.
    /// </summary>
    internal static string FitWords(string text, int words)
    {
        static int Count(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (Count(text) <= words) return text;
        int allowed = words + words / 10, kept = 0;
        var fitting = new List<string>();
        foreach (var sentence in Regex.Split(text.Trim(), @"(?<=[.!?])\s+"))
        {
            var n = Count(sentence);
            if (kept + n > allowed) break;
            fitting.Add(sentence); kept += n;
        }
        if (kept >= words / 2) return string.Join(" ", fitting);
        var cut = string.Join(" ", text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(words));
        var pause = cut.LastIndexOfAny([',', ';', ':']);
        if (pause > cut.Length / 2) cut = cut[..pause];
        return cut.TrimEnd(',', ';', ':', ' ', '.') + ".";
    }

    /// <summary>
    /// The Lightbox's "polish" button (EnhanceBtn): rewrites its prompt for the chosen picture model's length. The soul writes when
    /// Settings say "By the soul", otherwise the neutral writer (clicking the button is asking for it, so Off still
    /// writes). A chat model the Lightbox rested for a picture wakes for it, after the Lightbox's picture engine lets
    /// go of the card. Writer is the soul's name, or null for the neutral writer. Never throws except when cancelled.
    /// </summary>
    internal async Task<(string? Text, string? Writer, string? Note)> EnhanceLightboxPromptAsync(
        string prompt, ModelArchInfo arch, Action<string> stage, CancellationToken ct)
    {
        bool bySoul = _settings.PictureEnhancement == "Soul";
        var soulName = _souls.Active?.Name is { Length: > 0 } n ? n : "Your soul";
        if (_backend is ILocalModelBackend { IsModelLoaded: false } && _modelLoaded)
            _imgGen?.ReleaseEngine();   // the Lightbox isn't painting (it's enhancing), so its engine can step aside
        if (await ReadyToWriteAsync(stage, ct) is { } notReady) return (null, null, notReady);
        stage(arch.Style.UsesTags ? (bySoul ? $"{soulName} is choosing the tags…" : "Writing the tags…")
            : bySoul ? $"{soulName} is rewriting your prompt…" : "Writing a detailed description…");
        var text = await EnhancePictureDescriptionAsync(_backend!, prompt, bySoul, arch, ct);
        return text is null ? (null, null, "the chat model couldn't write a description just now") : (text, bySoul ? soulName : null, null);
    }

    /// <summary>
    /// Makes sure the chat model can write a description: null when it's ready, otherwise a short plain reason.
    /// A model that a studio rested for its work wakes up (through the backend itself, because
    /// LoadModelAsync(ModelInfo) waits while a studio holds the card). Throws only when cancelled.
    /// </summary>
    private async Task<string?> ReadyToWriteAsync(Action<string> stage, CancellationToken ct)
    {
        const string noModel = "no chat model is loaded to write a detailed description";
        if (_backend is not { } backend || !_modelLoaded) return noModel;
        if (backend is ILocalModelBackend { IsModelLoaded: false } local)
        {
            if (string.IsNullOrEmpty(_settings.LastModelPath)) return noModel;
            stage("Waking the chat model to write the description…");
            try
            {
                using (BeginLoadingCard(_settings.LastModelPath))
                    await local.LoadModelAsync(_settings.LastModelPath, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            ct.ThrowIfCancellationRequested();
            if (!local.IsModelLoaded) return "the chat model couldn't wake up to write a description";
        }
        return null;
    }

    /// <summary>
    /// One description from the chat model, for pictures and the Video Studio. It may take as long as it needs while words
    /// keep coming (a processor-only computer is slow); null when it fails or goes quiet (<see cref="DescriptionPatience"/>),
    /// and the person's own words are used then. Throws only when <paramref name="ct"/> is cancelled.
    /// </summary>
    private static Task<string?> WriteDescriptionAsync(ILLMBackend backend, string system, string request, CancellationToken ct) =>
        WriteDescriptionAsync(backend, system, request, DescriptionPatience.Usual, CleanDescription, ct);

    private static Task<string?> WriteDescriptionAsync(ILLMBackend backend, string system, string request,
        DescriptionPatience patience, CancellationToken ct) =>
        WriteDescriptionAsync(backend, system, request, patience, CleanDescription, ct);

    /// <param name="clean">Tidies what came back: <see cref="CleanDescription"/> for words, <see cref="PromptStyles.CleanTags"/> for tags.</param>
    private static async Task<string?> WriteDescriptionAsync(ILLMBackend backend, string system, string request,
        DescriptionPatience patience, Func<string?, string?> clean, CancellationToken ct)
    {
        var history = new List<ConversationMessage>
        {
            new(MessageRole.System, system.Trim()),
            new(MessageRole.User, request),
        };
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = new DescriptionWatch(patience);
        void Done(string text) => result.TrySetResult(text);
        void Failed(string _) => result.TrySetResult(null);
        void Heard(string _) => watch.Heard();
        backend.OnComplete += Done;
        backend.OnError += Failed;
        backend.OnToken += Heard;
        backend.OnThinkingComplete += Heard;   // a thinking model's thoughts show it's still working too
        bool gaveUp = false;
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // A description needs no private reasoning first: without it, it takes seconds instead of a minute or more
            var send = Task.Run(() => backend.SendWithoutThinkingAsync(history, stop.Token));
            // Look again exactly when time would run out; words that came meanwhile move that moment later
            while (await Task.WhenAny(send, Task.Delay(watch.Remaining + TimeSpan.FromMilliseconds(20))) != send)
            {
                if (!watch.TimeIsUp) continue;
                gaveUp = true;
                stop.Cancel();
                break;
            }
            // Wait for the backend to let go, so the chat model is really free when this returns
            try { await send; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }   // the person's own words will do
        }
        finally
        {
            backend.OnComplete -= Done;
            backend.OnError -= Failed;
            backend.OnToken -= Heard;
            backend.OnThinkingComplete -= Heard;
        }
        ct.ThrowIfCancellationRequested();
        // Stopped backends still report what they had written: half a description is not one
        if (gaveUp) return null;
        return result.Task.IsCompletedSuccessfully ? clean(result.Task.Result) : null;
    }

    /// <summary>One plain paragraph: no quotes, labels, Markdown, line breaks or dashes used as commas.</summary>
    internal static string? CleanDescription(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Regex.Replace(text, @"[*_`#>]+", "");
        t = Regex.Replace(t, @"^\s*(description|prompt|picture|image)\s*:\s*", "", RegexOptions.IgnoreCase);
        // The words land in the prompt box for the person to read and edit: a dash between clauses becomes a comma
        // (an en dash between numbers stays)
        t = Regex.Replace(t, @"\s*\u2014\s*|\s+\u2013\s+", ", ");
        t = Regex.Replace(t, @",\s*([,.;:!?])", "$1");
        t = Regex.Replace(t, @"\s+", " ").Trim().Trim('"', '\u201C', '\u201D', '\'', ',').Trim();
        if (t.Length > 1200) t = t[..1200];
        return t.Length < 3 ? null : t;
    }

    /// <summary>Restores a saved chat picture into its bubble (scaled for the chat, so long chats stay light).</summary>
    private static Bitmap? LoadChatPicture(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try { using var s = File.OpenRead(path); return Bitmap.DecodeToWidth(s, 880); }
        catch { return null; }
    }
}

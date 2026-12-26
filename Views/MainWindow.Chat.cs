using System.Diagnostics;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using TalkBuddy.Backends;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Views;

public partial class MainWindow
{
    /// <summary>The "/" menu's commands that work typed in full (/picture and its aliases take a description instead).</summary>
    private static readonly string[] TypedCommands = ["/video", "/lightbox", "/soul", "/model", "/memory", "/journal", "/new", "/export", "/talk"];

    /// <summary>True for text that runs a command rather than talking to the model, so it can be sent with no chat model.</summary>
    internal static bool IsCommandText(string? text)
    {
        var t = text?.Trim() ?? "";
        return TypedCommands.Contains(t, StringComparer.OrdinalIgnoreCase) || IsPictureCommand(t, out _);
    }

    private void SyncMemoryFromNotes()
    {
        if (_memory is null) return;
        try { _memory.TryReplaceNotes(_notes.Load()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Saved notes and the facts that fit this message go on the newest message when memory is on.
    /// Pinned facts go on the outgoing system message. A problem reading notes still sends facts.
    /// A problem reading memory leaves the reply to go out without it. Automatic context uses the small end of the budget.
    /// </summary>
    internal List<ConversationMessage> WithMemory(List<ConversationMessage> history)
    {
        if (!_settings.MemoryEnabled || _memory is null) return history;
        try { _memory.TryReplaceNotes(_notes.Load()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try
        {
            int tokens = _settings.ContextAuto ? 4096 : (int)_settings.ContextSize;
            var soul = _souls.Active?.Name;
            var question = MemoryStore.QuestionOf(history);
            var recall = _memory.RecallText(MemoryStore.BudgetChars(tokens), question, soul);
            return MemoryStore.Apply(history, recall, _memory.PinnedBlock(soul));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return history;
        }
    }

    /// <summary>Runs a menu command typed in full, like clicking its row in the "/" menu. True when one ran.</summary>
    private bool RunTypedCommand(string text)
    {
        var none = new RoutedEventArgs();
        Action? run = text.Trim().ToLowerInvariant() switch
        {
            "/video"    => () => OpenVideoStudio(),
            "/lightbox" => OpenImageStudio,
            "/soul"     => () => SoulPickerBtn_Click(this, none),
            "/model"    => () => ModelPickerBtn_Click(this, none),
            "/memory"   => () => OpenMemory(),
            "/journal"  => () => JournalOpenBtn_Click(this, none),
            "/new"      => () => NewChatBtn_Click(this, none),
            "/export"   => () => ExportBtn_Click(this, none),
            "/talk"     => StartHandsFree,
            _ => null,
        };
        if (run is null) return false;
        InputBox.Text = "";
        CommandPopup.IsOpen = false;
        run();
        return true;
    }

    /// <summary>Send is open for a chat turn, or for a command (pictures and windows need no chat model).</summary>
    private void RefreshSendButton() =>
        SendBtn.IsEnabled = CanStartTurn || (ModelIsFree && IsCommandText(InputBox.Text));

    private async void SendMessage(string? textOverride = null, bool replaceLastExchange = false)
    {
        var text = textOverride ?? InputBox.Text?.Trim() ?? "";
        // Pictures go with the message: the composer's waiting ones, or (retry, edit) the ones the message already had.
        // A message can be only pictures, with no words.
        var keptPictures = replaceLastExchange ? _chat.LastUserMessage?.Pictures : null;
        bool withPictures = (textOverride is null && HasPendingPictures) || keptPictures is { Count: > 0 };
        if (string.IsNullOrWhiteSpace(text) && !withPictures) return;
        if (IsPictureCommand(text, out var pictureOf))
        {
            PaintInChat(text, pictureOf, replaceLastExchange, fromComposer: textOverride is null);
            return;
        }
        // The "/" menu's commands typed in full ("/new", "/soul"...) run instead of going to the model
        if (textOverride is null && RunTypedCommand(text)) return;
        if (!CanStartTurn) return;
        StopFactPull();

        if (_backend is ILocalModelBackend llmReload && !llmReload.IsModelLoaded)
        {
            if (string.IsNullOrEmpty(_settings.LastModelPath)) { SetStatus("Choose a chat model before retrying."); return; }
            _isIdle = false;
            _wasStopped = false;
            // Give Stop/Escape something to cancel. The native load itself can't be interrupted
            // midway, but a stop means "don't send this" once the load returns.
            var reloadCts = new CancellationTokenSource();
            _cts = reloadCts;
            SetSendingState(true);
            SetStatus("Reloading chat model… (Stop cancels sending this message)");
            string? loadError = null;
            bool reloadStopped;
            try
            {
                using (BeginLoadingCard(_settings.LastModelPath))
                    await llmReload.LoadModelAsync(_settings.LastModelPath, reloadCts.Token);
                if (!llmReload.IsModelLoaded) loadError = llmReload.LastLoadException?.Message ?? "The model did not load.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { loadError = ex.Message; }
            finally
            {
                reloadStopped = reloadCts.IsCancellationRequested;
                if (ReferenceEquals(_cts, reloadCts)) _cts = null;
                reloadCts.Dispose();
            }
            _isIdle = true;
            _wasStopped = false;

            // This reload happened implicitly (not via the picker), so the header and the tool
            // tier's ModelInfo may be stale. Sync them to the model that is actually loaded.
            if (llmReload.IsModelLoaded)
            {
                var reloaded = _models.Models.FirstOrDefault(m => m.Id == _settings.LastModelPath);
                if (reloaded is not null && _models.Active?.Id != reloaded.Id)
                {
                    _models.SetActive(reloaded);
                    SetModelDisplay(reloaded);
                }
            }

            if (reloadStopped || loadError is not null) EndHandsFree(null);
            if (reloadStopped)
            {
                SetSendingState(false);
                SetStatus(llmReload.IsModelLoaded
                    ? "Stopped. The chat model is ready, and your message was not sent."
                    : "Stopped before the chat model reloaded. Your message was not sent.");
                return;
            }
            if (loadError is not null)
            {
                SetSendingState(false);
                SetStatus($"Couldn't reload the chat model: {loadError}. Your question is kept; select a model and retry.");
                return;
            }
        }

        // Replace only after model preflight succeeds. The composer's next-message draft is preserved.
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
        if (textOverride is null) InputBox.Clear();
        var pictures = textOverride is null ? TakePendingPictures() : keptPictures;
        _isIdle = false; _userScrolled = false; _wasStopped = false;
        _chat.AddUserMessage(text, pictures);
        _bobbles.Add(new ChatBubbleVM { Role = MessageRole.User, Content = text, UserPictures = pictures, Arrives = true });
        var bubble = new ChatBubbleVM { Role = MessageRole.Assistant, IsStreaming = true, Arrives = true };
        _bobbles.Add(bubble); // Always show a waiting state, including prompt-based tool turns.
        var speech = BeginReplySpeech(bubble);   // reads the reply aloud as it arrives, when Settings says so
        SetSendingState(true);
        SaveChatTurn(); // A crash or restart must not lose the unanswered question.
        ScrollToBottom();

        var cancellation = new CancellationTokenSource();
        _cts = cancellation;
        var ct = cancellation.Token;
        var history = WithMemory(Documents.BuildHistory(_chat.GetInferenceHistory()));
        var tokens = new StreamingTextBuffer();
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var gate = new object();
        string? completedText = null, error = null, paintRequest = null;
        bool receivedCompletion = false, finished = false;
        int lastSecond = -1;
        string waitingFor = "Waiting for a reply";

        void Flush()
        {
            if (finished) return;
            if (tokens.TryFlush(out var content, out var count))
            {
                bubble.Content = content;
                speech?.Update(content);
                if (!string.IsNullOrEmpty(content) && HeaderOrb.Mood == Controls.OrbMood.Thinking) SetPresenceMood(Controls.OrbMood.Speaking);
                if (clock.Elapsed.TotalSeconds > 0.5 && count > 3 && !_wasStopped)
                    SetStatus($"Generating… {count / clock.Elapsed.TotalSeconds:F1} tok/s");
                ScrollToBottom();
            }
            int second = (int)clock.Elapsed.TotalSeconds;
            if (second == lastSecond) return;
            lastSecond = second;
            bubble.ProgressText = _wasStopped ? "Stopping the reply…" : $"{waitingFor}… {second}s";
            if (string.IsNullOrEmpty(bubble.Content))
                SetStatus(_wasStopped ? "Stopping the reply… retry will be available when the model stops."
                    : $"Waiting for the model… {second}s · Stop is available if you want to retry.");
        }
        string End()
        {
            finished = true; timer.Stop(); _stopStreaming = null;
            return tokens.Complete();
        }
        _stopStreaming = () =>
        {
            // The window is closing mid-reply. Record what already arrived so the save that
            // follows keeps it (the normal finalizer will see `finished` and skip itself).
            var partial = End();
            bubble.Content = partial;
            bubble.IsStreaming = false;
            bubble.IsStopped = true;
            _chat.AddAssistantMessage(partial, stopped: true,
                failure: string.IsNullOrWhiteSpace(partial) ? "Stopped before a reply was produced. You can retry your message." : null);
        };
        timer.Tick += (_, _) => Flush(); timer.Start();
        void OnToken(string token) => tokens.Append(token);
        void OnComplete(string final) { lock (gate) { receivedCompletion = true; completedText = final; } }
        void OnError(string message) { lock (gate) error = message; }
        void OnPaint(string description) { lock (gate) paintRequest = description; }
        void OnThinking(string thinking) => Dispatcher.UIThread.Post(() =>
        {
            NoteModelThinks();
            if (!finished) bubble.ThinkingContent = thinking;
        });
        void OnTool(string summary) => Dispatcher.UIThread.Post(() =>
        {
            if (finished) return;
            Flush();
            _bobbles.Add(new ChatBubbleVM { IsToolActivity = true, ToolSummary = summary, Arrives = true });
            ScrollToBottom();
        });

        Func<Task> run;
        Action detach;
        bool directFacts = false;   // a plain engine reply: a fact pull may continue this same conversation
        var think = ThinkThisTurn;   // the composer's "think" chip (the classic engine always thinks)
        // The painting tool, when the soul may paint this turn (0 = not offered; the classic engine's runner can't)
        int paintWords = 0;
        bool paintTags = false;   // the picture model reads tags (Pony, Illustrious, Anima...): the tool asks for them
        if (!_gbnfRunner.IsActive)
        {
            // A local server answers in milliseconds; a hung one mustn't hold the turn (Stop works meanwhile)
            using var offerLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            offerLimit.CancelAfter(TimeSpan.FromSeconds(5));
            try { (paintWords, paintTags) = await PaintOfferAsync(text, _agentRunner.IsActive, offerLimit.Token); }
            catch { paintWords = 0; }   // no painting this turn; the reply goes on
        }
        if (_gbnfRunner.IsActive)
        {
            var runner = _gbnfRunner;
            runner.OnToken += OnToken; runner.OnComplete += OnComplete; runner.OnError += OnError;
            runner.OnThinkingComplete += OnThinking; runner.OnToolActivity += OnTool;
            run = () => runner.RunAsync(history, _models.Active, ct);
            detach = () =>
            {
                runner.OnToken -= OnToken; runner.OnComplete -= OnComplete; runner.OnError -= OnError;
                runner.OnThinkingComplete -= OnThinking; runner.OnToolActivity -= OnTool;
            };
        }
        else if (_agentRunner.IsActive || paintWords > 0)
        {
            // The tool runner: with the workspace file tools (Settings, Tools), the painting tool, or both
            var runner = _agentRunner;
            bool fileTools = _agentRunner.IsActive;
            runner.OnToken += OnToken; runner.OnComplete += OnComplete; runner.OnError += OnError;
            runner.OnThinkingComplete += OnThinking; runner.OnToolActivity += OnTool; runner.OnPaintRequested += OnPaint;
            run = () => runner.RunAsync(history, _models.Active, ct, think, fileTools, paintWords, paintTags);
            detach = () =>
            {
                runner.OnToken -= OnToken; runner.OnComplete -= OnComplete; runner.OnError -= OnError;
                runner.OnThinkingComplete -= OnThinking; runner.OnToolActivity -= OnTool; runner.OnPaintRequested -= OnPaint;
            };
        }
        else
        {
            directFacts = true;
            var backend = _backend;
            backend.OnToken += OnToken; backend.OnComplete += OnComplete; backend.OnError += OnError; backend.OnThinkingComplete += OnThinking;
            run = think ? () => backend.SendAsync(history, ct) : () => backend.SendWithoutThinkingAsync(history, ct);
            detach = () =>
            {
                backend.OnToken -= OnToken; backend.OnComplete -= OnComplete; backend.OnError -= OnError; backend.OnThinkingComplete -= OnThinking;
            };
        }
        if (ChatPictures.Any(history))
        {
            // The model is shown pictures only when it can see them (otherwise a short note says one was shared); the
            // built-in engine starts its picture reader the first time
            var direct = run;
            var seeing = _backend;
            run = async () =>
            {
                bool canSee = await seeing.CanSeePicturesAsync(ct);
                if (canSee)
                {
                    waitingFor = "Getting ready to look at your picture";
                    await seeing.PrepareForPicturesAsync(null, ct);
                    waitingFor = "Waiting for a reply";
                }
                history = ChatPictures.ForModel(history, canSee);   // the runners above read this when they start
                await direct();
            };
        }
        try { await Task.Run(run, ct); }
        catch (OperationCanceledException) { /* The UI records cancellation after the provider releases its resources. */ }
        catch (Exception ex) { lock (gate) error = ex.Message; }
        finally
        {
            detach();
            // Queue after thinking/tool updates, and detach before enabling another turn.
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_cts, cancellation)) _cts = null;
                cancellation.Dispose();
                if (finished) return;
                var partial = End();
                var stopped = _wasStopped || ct.IsCancellationRequested;
                _wasStopped = false;
                string? final, failure, paint;
                bool completed;
                lock (gate) { final = completedText; failure = error; completed = receivedCompletion; paint = paintRequest; }
                // The soul chose to paint: the picture follows its reply
                bool paints = paint is not null && !stopped && string.IsNullOrWhiteSpace(failure);
                if (paints && string.IsNullOrWhiteSpace(final) && string.IsNullOrWhiteSpace(partial))
                {
                    // It answered with the picture alone: the picture is the reply
                    _bobbles.Remove(bubble);
                    if (speech is not null) StopSpeaking();
                    _isIdle = true;
                    SetSendingState(false);
                    HoldFactCandidate(text);
                    StartSoulPainting(paint!);
                    return;
                }
                if (!string.IsNullOrWhiteSpace(failure))
                    failure = $"The reply failed: {failure}. Use \"try again\" below your message.";
                else if (!completed || string.IsNullOrWhiteSpace(final))
                    failure = stopped && string.IsNullOrWhiteSpace(partial)
                        ? "Stopped before a reply was produced. You can retry your message."
                        : stopped ? null : "The model finished without a reply. Use \"try again\" below your message, or try another model.";

                bubble.Content = !string.IsNullOrWhiteSpace(final) ? final : partial;
                bubble.FailureMessage = failure ?? "";
                bubble.IsStopped = stopped;
                bubble.IsStreaming = false;
                if (speech is not null)
                {
                    if (stopped || failure is not null) StopSpeaking();
                    else speech.Finish(bubble.Content);
                }
                _chat.AddAssistantMessage(bubble.Content, stopped, failure);
                _isIdle = true;
                SetSendingState(false);
                SaveChatTurn();
                SelectCurrentInSidebar(); ScrollToBottom();
                if (failure is not null) SetStatus(stopped ? "Reply stopped. Retry is available below your message." : "No completed reply. Retry is available below your message.");
                else if (paints)
                {
                    HoldFactCandidate(text);
                    StartSoulPainting(paint!);
                }
                else if (!stopped)
                {
                    HoldFactCandidate(text);
                    if (directFacts)
                    {
                        var continued = history.ToList();
                        if (!string.IsNullOrWhiteSpace(bubble.Content))
                            continued.Add(new ConversationMessage(MessageRole.Assistant, bubble.Content));
                        NoteFactTurn(continued);
                    }
                    FlushFactOffer();
                }
                // Hands-free: listen again once the reply has been read aloud (a failed reply ends the conversation)
                if (failure is not null && !stopped) EndHandsFree(null);
                else ContinueHandsFree();
            });
        }
    }

    private void SaveChatTurn()
    {
        try { AutoSaveConversation(); }
        catch (Exception ex) { SetStatus($"Chat is still visible, but couldn't be saved: {ex.Message}"); }
    }

    private void StopBtn_Click(object? sender, RoutedEventArgs e)
    {
        StopSpeaking();
        if (_cts is null) return;
        _wasStopped = true;
        _cts.Cancel();
        _openToolConfirm?.Close(false);   // Stop also answers a waiting tool question with "Don't allow"
        StopBtn.IsEnabled = false;
        SetStatus("Stopping the reply… retry will be available when the model stops.");
    }

    private void RegenerateResponse() => ResendLatestPrompt(null);
    private void ResendEditedPrompt(string text) => ResendLatestPrompt(text);
    private void ResendLatestPrompt(string? replacement)
    {
        if (!CanStartTurn) return;
        var question = _chat.GetHistory().LastOrDefault(message => message.Role == MessageRole.User);
        if (question is not null) SendMessage(replacement ?? question.Content, replaceLastExchange: true);
    }
}

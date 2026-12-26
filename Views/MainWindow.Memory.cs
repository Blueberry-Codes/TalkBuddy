using Avalonia.Threading;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class MainWindow
{
    /// <summary>The person's latest message, held until the chat is idle enough to offer a fact from it.</summary>
    private string? _factCandidate;
    /// <summary>The conversation the reply just used, plus that reply, when the pull may continue it. Null skips the model.</summary>
    private IReadOnlyList<ConversationMessage>? _factHistory;
    /// <summary>How many held messages still needed the model. The pull runs on the 1st, 4th, 7th, and so on.</summary>
    private int _factLikeSeen;
    /// <summary>Bumped when a pull is dropped, so a late answer cannot offer after the next turn.</summary>
    private int _factEpoch;
    private CancellationTokenSource? _factPullCts;
    private Task? _factPullTask;
    /// <summary>The model answered while chat, paint, or the microphone was busy. The status line waits until that finishes.</summary>
    private bool _factStatusPending;
    /// <summary>Paint finish sets its own status before the offer line is added. A flush during that window would replace it.</summary>
    private bool _deferFactOffer;

    /// <summary>The reply used the built-in engine directly, so a pull can continue this conversation.</summary>
    internal void NoteFactTurn(IReadOnlyList<ConversationMessage>? history) =>
        _factHistory = history is { Count: > 0 } ? history.ToList() : null;

    /// <summary>The pull still running, or a completed task when none is. Checks wait on this.</summary>
    internal Task WhenFactPullDone() => _factPullTask ?? Task.CompletedTask;

    /// <summary>
    /// Keeps the person's message until the reply is finished and the machine is quiet.
    /// A new turn passes null, which drops a suggestion that was still waiting and stops a pull already running.
    /// </summary>
    internal void HoldFactCandidate(string? text)
    {
        StopFactPull();
        _factCandidate = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        _factHistory = null;
    }

    /// <summary>Stops a fact pull and ignores its answer. The chat slot is free for the next reply.</summary>
    private void StopFactPull()
    {
        _factEpoch++;
        var cts = _factPullCts;
        _factPullCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Offers facts from the held message once chat, painting, filming, and speech are idle.
    /// The short reader runs here. A message it missed can then ask the loaded model, which never delays this reply.
    /// A problem here does not block the reply.
    /// </summary>
    internal void FlushFactOffer()
    {
        try
        {
            if (_factStatusPending && FactMachineIsQuiet() && _memory is not null)
            {
                _factStatusPending = false;
                ShowFactWaiting(_memory.ListPending().Count);
            }
            if (_factCandidate is null) return;
            if (!FactMachineIsQuiet()) return;
            if (!_settings.MemoryEnabled || !_settings.MemorySuggest || _memory is null)
            {
                _factCandidate = null;
                _factHistory = null;
                return;
            }
            var text = _factCandidate;
            var history = _factHistory;
            _factCandidate = null;
            _factHistory = null;
            var offers = FactSuggest.FromMessage(text);
            if (offers.Count > 0)
            {
                int added = _memory.OfferAll(offers);
                if (added > 0) ShowFactWaiting(_memory.ListPending().Count);
            }
            if (history is not { Count: > 0 } || !FactPull.NeedsModel(text)) return;
            _factLikeSeen++;
            if (!FactPull.Due(_factLikeSeen)) return;
            StartFactPull(text, history);
        }
        catch (Exception)
        {
            // A suggestion must never stop the reply, the picture, or the next listen.
        }
    }

    private void StartFactPull(string text, IReadOnlyList<ConversationMessage> history)
    {
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _factPullCts = cts;
        int epoch = _factEpoch;
        _factPullTask = RunFactPull(text, history, epoch, cts);
    }

    private async Task RunFactPull(string text, IReadOnlyList<ConversationMessage> history, int epoch, CancellationTokenSource cts)
    {
        try
        {
            var json = await _backend.PullFactsAsync(history, FactPull.Instruction(text), cts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return;
            var offers = FactPull.Parse(json, text);
            if (offers.Count == 0) return;
            void Apply()
            {
                if (epoch != _factEpoch) return;
                if (!_settings.MemoryEnabled || !_settings.MemorySuggest || _memory is null) return;
                try
                {
                    int added = _memory.OfferAll(offers);
                    if (added <= 0) return;
                    // Hands-free starts listening a moment after the reply. The fact still waits in the list.
                    // The listening line stays until the machine is quiet.
                    if (FactMachineIsQuiet()) ShowFactWaiting(_memory.ListPending().Count);
                    else _factStatusPending = true;
                }
                catch (Exception)
                {
                    // The reply is already on screen. A late suggestion must not surface as a chat error.
                }
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            if (ReferenceEquals(_factPullCts, cts)) _factPullCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Zero does nothing. A painted picture keeps its own sentence, with this one after it.</summary>
    internal void ShowFactWaiting(int count)
    {
        if (count <= 0) return;
        var line = count == 1
            ? "A fact is waiting in What I remember. Nothing is saved until you accept it."
            : $"{count} facts are waiting in What I remember. Nothing is saved until you accept them.";
        var current = StatusText.Text ?? "";
        if (current.StartsWith("Painted with ", StringComparison.Ordinal)
            && !current.Contains("waiting in What I remember", StringComparison.Ordinal))
            SetStatus(current.TrimEnd() + " " + line);
        else
            SetStatus(line);
    }

    private bool FactMachineIsQuiet() =>
        !_deferFactOffer
        && ModelIsFree
        && !_chatPainting
        && _voiceOut?.IsSpeaking != true
        && _voiceIn?.IsRecording != true
        && !_transcribing;
}

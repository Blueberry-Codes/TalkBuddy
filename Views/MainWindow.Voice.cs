using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Views;

/// <summary>
/// Voice in the chat: the microphone in the composer (click, speak, click again; the words land in the
/// message box, or are sent if Settings says so), "listen" under each reply, and reading replies aloud as
/// they arrive (Settings > Voice). One <see cref="VoiceOut"/> for the window, so only one thing speaks.
/// The soul's own voice (<c>voice:</c> in its file) wins over Settings' voice.
/// </summary>
public partial class MainWindow
{
    private VoiceOut? _voiceOut;
    private VoiceIn? _voiceIn;
    private bool _transcribing;
    private ChatBubbleVM? _speakingBubble;

    private VoiceOut Voice
    {
        get
        {
            if (_voiceOut is not null) return _voiceOut;
            _voiceOut = new VoiceOut();
            _voiceOut.SpeakingChanged += speaking => Dispatcher.UIThread.Post(() => OnSpeakingChanged(speaking));
            _voiceOut.Problem += message => Dispatcher.UIThread.Post(() => SetStatus(message));
            return _voiceOut;
        }
    }

    /// <summary>The voice the current soul speaks with.</summary>
    private string CurrentVoiceId => _souls.Active?.Voice is { Length: > 0 } own ? own : _settings.VoiceName;

    private const string VoiceFilesMissing =
        "Voice needs its files first. The online helper's Voice card downloads them (about 225 MB), once.";

    // ── Speaking ────────────────────────────────────────────────────────────

    /// <summary>For a reply that is starting: speaks it as it arrives when Settings says so, else null.</summary>
    private StreamingSpeech? BeginReplySpeech(ChatBubbleVM bubble)
    {
        // Hands-free conversations always speak their replies
        if ((!_settings.ReadRepliesAloud && !_handsFree) || !VoiceOut.Available) return null;
        Voice.Stop();
        SetSpeakingBubble(bubble);
        return new StreamingSpeech(Voice, CurrentVoiceId, _settings.VoiceSpeed);
    }

    /// <summary>"listen" under a reply: reads it aloud, or stops if it's the one being read.</summary>
    internal void ListenTo(ChatBubbleVM bubble)
    {
        if (ReferenceEquals(_speakingBubble, bubble) && _voiceOut?.IsSpeaking == true) { StopSpeaking(); return; }
        if (!VoiceOut.Available) { SetStatus(VoiceFilesMissing); return; }
        Voice.Stop();
        SetSpeakingBubble(bubble);
        Voice.Say(bubble.Content, CurrentVoiceId, _settings.VoiceSpeed);
    }

    private void StopSpeaking()
    {
        _voiceOut?.Stop();
        SetSpeakingBubble(null);
    }

    private void OnSpeakingChanged(bool speaking)
    {
        if (!speaking) SetSpeakingBubble(null);
        if (!speaking && _isIdle) ContinueHandsFree();
        if (!speaking) FlushFactOffer();
        // The orb speaks along while nothing else is going on.
        if (_isIdle && _voiceIn?.IsRecording != true)
            SetPresenceMood(speaking ? Controls.OrbMood.Speaking : Controls.OrbMood.Idle);
    }

    private void SetSpeakingBubble(ChatBubbleVM? bubble)
    {
        if (_speakingBubble is not null && !ReferenceEquals(_speakingBubble, bubble)) _speakingBubble.IsSpeakingAloud = false;
        _speakingBubble = bubble;
        if (bubble is not null) bubble.IsSpeakingAloud = true;
    }

    // ── Listening ───────────────────────────────────────────────────────────

    private async void MicBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_transcribing) return;
        if (_handsFree)
        {
            // Clicking the microphone ends the conversation; words already spoken still go
            _handsFree = false;
            _listenAgain?.Stop();
            if (_voiceIn?.IsRecording == true && _handsFreeDetector?.HeardSpeech == true) await FinishListeningAsync(send: true);
            else
            {
                if (_voiceIn?.IsRecording == true) { _voiceIn.Cancel(); ShowListening(false); }
                StopSpeaking();
                ShowListening(false);
                SetStatus("Hands-free conversation ended.");
            }
            return;
        }
        if (_voiceIn?.IsRecording == true) { await FinishListeningAsync(); return; }
        if (_settings.HandsFree) { StartHandsFree(); return; }
        if (!ReadyToListen()) return;
        StopSpeaking();
        try { EnsureVoiceIn().Start(); }
        catch (Exception ex) { SetStatus("The microphone couldn't start: " + ex.Message); return; }
        ShowListening(true);
        SetStatus("Listening… click the microphone again when you're done (Esc cancels).");
    }

    /// <summary>The listening files and a microphone are there; otherwise the status line says what's missing.</summary>
    private bool ReadyToListen()
    {
        if (VoiceFiles.ListeningModel(_settings.ListeningModelName) is null) { SetStatus(VoiceFilesMissing); return false; }
        if (!VoiceIn.HasMicrophone) { SetStatus("No microphone found. Plug one in, or check Windows' sound settings."); return false; }
        return true;
    }

    private VoiceIn EnsureVoiceIn()
    {
        if (_voiceIn is not null) return _voiceIn;
        _voiceIn = new VoiceIn();
        _voiceIn.Level += level => Dispatcher.UIThread.Post(() => ShowLevel(level));
        _voiceIn.StoppedOnItsOwn += why => Dispatcher.UIThread.Post(async () =>
        {
            if (_voiceIn?.IsRecording != true) return;
            SetStatus(why);
            await FinishListeningAsync();
        });
        _voiceIn.Ended += outcome => Dispatcher.UIThread.Post(() => OnHandsFreeListenEnded(outcome));
        return _voiceIn;
    }

    /// <param name="send">Send the words (hands-free), or leave them in the box; null follows Settings ("After I speak").</param>
    private async Task FinishListeningAsync(bool? send = null)
    {
        if (_voiceIn is null) return;
        var samples = _voiceIn.Stop();
        ShowListening(false);
        var model = VoiceFiles.ListeningModel(_settings.ListeningModelName);
        if (model is null) { SetStatus(VoiceFilesMissing); EndHandsFree(null); return; }
        _transcribing = true;
        MicBtn.IsEnabled = false;
        SetStatus("Writing down what you said…");
        bool listenAgain = false;
        bool sent = false;
        try
        {
            var heard = await VoiceIn.TranscribeAsync(samples, model);
            if (heard.Length == 0)
            {
                // Hands-free: a sound that wasn't words (a cough, a door); just keep listening
                if (_handsFree) listenAgain = true;
                else SetStatus("I didn't catch anything. Try again a little closer to the microphone.");
                return;
            }
            var draft = InputBox.Text?.TrimEnd() ?? "";
            InputBox.Text = draft.Length > 0 ? draft + " " + heard : heard;
            InputBox.CaretIndex = InputBox.Text.Length;
            InputBox.Focus();
            if ((send ?? _settings.SendAfterSpeaking) && CanStartTurn)
            {
                SendMessage();
                sent = true;
            }
            else
            {
                EndHandsFree(null);
                SetStatus("Here's what I heard. Change anything you like, then press Enter.");
            }
        }
        catch (Exception ex) { EndHandsFree(null); SetStatus("Couldn't write that down: " + ex.Message); }
        finally
        {
            _transcribing = false;
            MicBtn.IsEnabled = true;
            if (!sent) FlushFactOffer();
            if (listenAgain) ListenForTurn();
        }
    }

    /// <summary>Esc while listening: stop and forget what was recorded (and end a hands-free conversation).</summary>
    private bool CancelListening()
    {
        if (_voiceIn?.IsRecording != true) return false;
        _voiceIn.Cancel();
        ShowListening(false);
        if (_handsFree) EndHandsFree("Hands-free conversation ended.");
        else SetStatus("Stopped listening.");
        return true;
    }

    // ── Hands-free conversation ─────────────────────────────────────────────
    // Listen; when the person pauses, write it down and send it; read the reply aloud; then listen again. The microphone
    // is closed while the soul speaks, so it never hears itself. Ends with the microphone, Esc, or a quiet spell.

    private bool _handsFree;
    private SpeechDetector? _handsFreeDetector;
    private DispatcherTimer? _listenAgain;

    /// <summary>The "/" menu's "Talk hands-free" row.</summary>
    private void TalkCommandBtn_Click(object? sender, RoutedEventArgs e)
    {
        CommandPopup.IsOpen = false;
        InputBox.Text = "";
        StartHandsFree();
    }

    /// <summary>Starts a hands-free conversation (the microphone with Settings' "Talk hands-free", or /talk).</summary>
    private void StartHandsFree()
    {
        if (_transcribing || _voiceIn?.IsRecording == true || !ReadyToListen()) return;
        if (!CanStartTurn) { SetStatus("Choose a chat model, and wait for any reply to finish, then talk hands-free."); return; }
        _handsFree = true;
        StopSpeaking();
        ListenForTurn();
    }

    private void ListenForTurn()
    {
        if (!_handsFree || _voiceIn?.IsRecording == true) return;
        _handsFreeDetector = new SpeechDetector();
        try { EnsureVoiceIn().Start(_handsFreeDetector); }
        catch (Exception ex) { EndHandsFree("The microphone couldn't start: " + ex.Message); return; }
        ShowListening(true);
        SetStatus("Talking hands-free: just speak, and pause when you're done. The microphone or Esc ends it.");
    }

    private async void OnHandsFreeListenEnded(ListenOutcome outcome)
    {
        if (!_handsFree || _voiceIn?.IsRecording != true) return;
        if (outcome == ListenOutcome.NothingHeard)
        {
            _voiceIn.Cancel();
            ShowListening(false);
            EndHandsFree("Stopped listening after a quiet spell. Click the microphone to talk again.");
            return;
        }
        await FinishListeningAsync(send: true);   // Finished, or the longest a turn may be
    }

    /// <summary>A reply (and its reading aloud) is over: listen for the next turn, after a moment's gap.</summary>
    private void ContinueHandsFree()
    {
        if (!_handsFree) return;
        _listenAgain?.Stop();
        _listenAgain = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Normal, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            // The soul's last word shouldn't be heard as the person's, and nothing else may be going on
            if (_handsFree && _isIdle && _voiceOut?.IsSpeaking != true && _voiceIn?.IsRecording != true && !_transcribing) ListenForTurn();
        });
        _listenAgain.Start();
    }

    private void EndHandsFree(string? why)
    {
        if (!_handsFree) return;
        _handsFree = false;
        _listenAgain?.Stop();
        if (_voiceIn?.IsRecording == true) _voiceIn.Cancel();
        ShowListening(false);
        if (why is not null) SetStatus(why);
    }

    private void ShowListening(bool on)
    {
        MicBtn.Classes.Set("on", on || _handsFree);   // lit for the whole of a hands-free conversation
        MicRing.IsVisible = on;
        MicRing.RenderTransform = new ScaleTransform(1, 1);
        if (this.TryFindResource(on || _handsFree ? "TextAccent" : "TextSecondary", out var brush) && brush is IBrush b)
            MicIcon.SetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty, b);
        InputBox.PlaceholderText = on && _handsFree ? "Listening… just speak, and pause when you're done"
                                 : on ? "Listening… click the microphone again when you're done"
                                 : "Say something, or type / for commands";
        SetPresenceMood(on ? Controls.OrbMood.Thinking : Controls.OrbMood.Idle);
        if (!on) UpdateStatus();
    }

    private void ShowLevel(double level)
    {
        if (_voiceIn?.IsRecording != true) return;
        // Gentle Animations off: keep the ring still.
        double scale = _settings.GentleAnimations ? 1 + Math.Min(0.35, level * 0.6) : 1;
        MicRing.RenderTransform = new ScaleTransform(scale, scale);
    }

    private void DisposeVoice()
    {
        try { _voiceIn?.Dispose(); } catch { }
        try { _voiceOut?.Dispose(); } catch { }
        _voiceIn = null;
        _voiceOut = null;
    }
}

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
        if (!_settings.ReadRepliesAloud || !VoiceOut.Available) return null;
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
        if (_voiceIn?.IsRecording == true) { await FinishListeningAsync(); return; }
        if (VoiceFiles.ListeningModel(_settings.ListeningModelName) is null) { SetStatus(VoiceFilesMissing); return; }
        if (!VoiceIn.HasMicrophone) { SetStatus("No microphone found. Plug one in, or check Windows' sound settings."); return; }
        StopSpeaking();
        if (_voiceIn is null)
        {
            _voiceIn = new VoiceIn();
            _voiceIn.Level += level => Dispatcher.UIThread.Post(() => ShowLevel(level));
            _voiceIn.StoppedOnItsOwn += why => Dispatcher.UIThread.Post(async () =>
            {
                if (_voiceIn?.IsRecording != true) return;
                SetStatus(why);
                await FinishListeningAsync();
            });
        }
        try { _voiceIn.Start(); }
        catch (Exception ex) { SetStatus("The microphone couldn't start: " + ex.Message); return; }
        ShowListening(true);
        SetStatus("Listening… click the microphone again when you're done (Esc cancels).");
    }

    private async Task FinishListeningAsync()
    {
        if (_voiceIn is null) return;
        var samples = _voiceIn.Stop();
        ShowListening(false);
        var model = VoiceFiles.ListeningModel(_settings.ListeningModelName);
        if (model is null) { SetStatus(VoiceFilesMissing); return; }
        _transcribing = true;
        MicBtn.IsEnabled = false;
        SetStatus("Writing down what you said…");
        try
        {
            var heard = await VoiceIn.TranscribeAsync(samples, model);
            if (heard.Length == 0) { SetStatus("I didn't catch anything. Try again a little closer to the microphone."); return; }
            var draft = InputBox.Text?.TrimEnd() ?? "";
            InputBox.Text = draft.Length > 0 ? draft + " " + heard : heard;
            InputBox.CaretIndex = InputBox.Text.Length;
            InputBox.Focus();
            if (_settings.SendAfterSpeaking && CanStartTurn) SendMessage();
            else SetStatus("Here's what I heard. Change anything you like, then press Enter.");
        }
        catch (Exception ex) { SetStatus("Couldn't write that down: " + ex.Message); }
        finally
        {
            _transcribing = false;
            MicBtn.IsEnabled = true;
        }
    }

    /// <summary>Esc while listening: stop and forget what was recorded.</summary>
    private bool CancelListening()
    {
        if (_voiceIn?.IsRecording != true) return false;
        _voiceIn.Cancel();
        ShowListening(false);
        SetStatus("Stopped listening.");
        return true;
    }

    private void ShowListening(bool on)
    {
        MicBtn.Classes.Set("on", on);
        MicRing.IsVisible = on;
        MicRing.RenderTransform = new ScaleTransform(1, 1);
        if (this.TryFindResource(on ? "TextAccent" : "TextSecondary", out var brush) && brush is IBrush b)
            MicIcon.SetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty, b);
        InputBox.PlaceholderText = on ? "Listening… click the microphone again when you're done"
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>Settings > Voice: reading replies aloud, the default voice and speed, and how listening works.</summary>
public partial class SettingsWindow
{
    private List<string> _listeningFiles = [];
    private int _voiceAtStart = -1, _listeningAtStart = -1;   // what the lists showed on opening
    private VoiceOut? _sampleVoice;

    private void LoadVoiceValues()
    {
        ReadAloudChk.IsChecked = _settings.ReadRepliesAloud;
        VoiceCombo.ItemsSource = VoiceFiles.EnglishVoices.Select(v => $"{v.Name}, {v.Description}").ToList();
        VoiceCombo.SelectedIndex = Math.Max(0, VoiceFiles.EnglishVoices.ToList().FindIndex(v => v.Id == _settings.VoiceName));
        _voiceAtStart = VoiceCombo.SelectedIndex;
        VoiceSpeedSlider.Value = Math.Clamp(_settings.VoiceSpeed, 0.7, 1.4);
        VoiceSpeedLabel.Text = SpeedText(VoiceSpeedSlider.Value);
        AfterSpeakingCombo.SelectedIndex = _settings.HandsFree ? 2 : _settings.SendAfterSpeaking ? 1 : 0;

        _listeningFiles = VoiceFiles.ListeningModels().ToList();
        ListeningCombo.ItemsSource = _listeningFiles.Count > 0
            ? _listeningFiles.Select(VoiceFiles.ListeningLabel).ToList()
            : new List<string> { "None on this computer yet" };
        ListeningCombo.IsEnabled = _listeningFiles.Count > 1;
        ListeningCombo.SelectedIndex = Math.Max(0, _listeningFiles.FindIndex(f =>
            Path.GetFileName(f).Equals(_settings.ListeningModelName, StringComparison.OrdinalIgnoreCase)));
        _listeningAtStart = ListeningCombo.SelectedIndex;

        bool speaking = VoiceOut.Available, listening = _listeningFiles.Count > 0;
        VoiceFilesStatus.Text = (speaking, listening) switch
        {
            (true, true) => "Ready. Click the microphone beside the message box to talk, and \"listen\" under any reply to hear it.",
            (true, false) => "TalkBuddy can speak, but can't listen yet: the online helper's Voice card downloads the listening model.",
            (false, true) => "TalkBuddy can listen, but can't speak yet: the online helper's Voice card downloads the speaking model.",
            _ => "Voice needs two files first, about 225 MB together. The online helper's Voice card downloads them, once; after that everything works offline.",
        };
        VoiceSampleBtn.IsEnabled = speaking;
    }

    private void SaveVoiceValues()
    {
        _settings.ReadRepliesAloud = ReadAloudChk.IsChecked == true;
        // Only a choice the person made is written: an unset or unknown voice, or "the quickest listening model found",
        // stays as it was instead of being pinned to whatever the list showed first
        if (VoiceCombo.SelectedIndex >= 0 && VoiceCombo.SelectedIndex != _voiceAtStart)
            _settings.VoiceName = VoiceFiles.EnglishVoices[VoiceCombo.SelectedIndex].Id;
        _settings.VoiceSpeed = (float)Math.Round(VoiceSpeedSlider.Value, 2);
        _settings.SendAfterSpeaking = AfterSpeakingCombo.SelectedIndex >= 1;
        _settings.HandsFree = AfterSpeakingCombo.SelectedIndex == 2;
        if (_listeningFiles.Count > 0 && ListeningCombo.SelectedIndex >= 0 && ListeningCombo.SelectedIndex != _listeningAtStart)
            _settings.ListeningModelName = Path.GetFileName(_listeningFiles[ListeningCombo.SelectedIndex]);
        _sampleVoice?.Stop();
    }

    private static string SpeedText(double speed) => Math.Abs(speed - 1) < 0.01 ? "normal" : $"{speed:0.00}x";

    private void VoiceSpeedSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (VoiceSpeedLabel is not null) VoiceSpeedLabel.Text = SpeedText(VoiceSpeedSlider.Value);
    }

    private void VoiceSampleBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_sampleVoice?.IsSpeaking == true) { _sampleVoice.Stop(); return; }
        if (VoiceCombo.SelectedIndex < 0) return;
        var voice = VoiceFiles.EnglishVoices[VoiceCombo.SelectedIndex];
        if (_sampleVoice is null)
        {
            _sampleVoice = new VoiceOut();
            _sampleVoice.SpeakingChanged += speaking => Dispatcher.UIThread.Post(() => VoiceSampleText.Text = speaking ? "Stop" : "Listen");
            _sampleVoice.Problem += message => Dispatcher.UIThread.Post(() => VoiceFilesStatus.Text = message);
            Closed += (_, _) => _sampleVoice?.Dispose();
        }
        _sampleVoice.Say($"Hello, I'm {voice.Name}. This is how I'd sound when we talk.", voice.Id, (float)VoiceSpeedSlider.Value);
    }
}

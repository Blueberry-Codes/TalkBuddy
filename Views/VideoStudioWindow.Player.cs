using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using TalkBuddy.Helpers;

namespace TalkBuddy.Views;

// The Video Studio's player: every frame of the chosen take decoded up front (SkiaSharp, no video
// library), shown in step with a clock (a timer alone runs a little slow, which would leave the picture
// behind the sound). Play/pause, a frame back or forward, a scrub bar with marks where "Keep going"
// joined clips, loop, 0.5x / 1x / 2x speed, and the sound of clips that have it (LTX-2.3's AVIs).
public partial class VideoStudioWindow
{
    private List<AnimatedFrames.Frame> _frames = [];
    private int _frameIndex;
    private bool _playing = true;
    private bool _loop = true;
    private double _speed = 1;
    private bool _settingSlider;
    private int _loadGeneration;
    private readonly DispatcherTimer _player = new();
    private readonly System.Diagnostics.Stopwatch _frameClock = new();
    private int _clockFrom;   // the frame the clock started at

    private double FrameRate => _selected?.Fps is > 0 and var fps ? fps : 16;

    /// <summary>The widest frames the player keeps: an enhanced take is shown at this width (its file keeps every pixel).</summary>
    internal const int PlayerWidth = 1280;

    /// <summary>Decodes a take and starts playing it from the beginning.</summary>
    private async Task ShowTake(Take take)
    {
        StopPlayback();   // (stopping bumps the generation itself: take ours after it)
        int generation = ++_loadGeneration;
        EmptyStage.IsVisible = false;
        StageImage.Source = take.Thumb;
        List<AnimatedFrames.Frame> frames;
        AviClip? sound;
        try
        {
            var data = await Task.Run(() => File.ReadAllBytes(take.Path));
            frames = await Task.Run(() => AnimatedFrames.Decode(data, (int)Math.Round(1000 / Math.Max(1, take.Fps)), PlayerWidth));
            sound = await Task.Run(() => SoundOf(data));
        }
        catch (Exception ex)
        {
            if (generation == _loadGeneration) SetStatus($"Couldn't open {Path.GetFileName(take.Path)}: {ex.Message}");
            return;
        }
        if (generation != _loadGeneration || IsClosedWindow)
        {
            foreach (var f in frames) f.Picture.Dispose();
            return;
        }
        if (frames.Count == 0) { SetStatus("The clip was saved, but TalkBuddy couldn't play it here."); return; }

        _frames = frames;
        _frameIndex = 0;
        LoadSound(sound);
        take.Frames = frames.Count;
        _settingSlider = true;
        ScrubSlider.Maximum = Math.Max(1, frames.Count - 1);
        ScrubSlider.Value = 0;
        _settingSlider = false;
        PlayBadgeText.Text = $"Take {take.N} · {(frames.Count - 1) / take.Fps:0.0} s · {frames.Count} frames · {take.Width} × {take.Height}";
        PlayBadge.IsVisible = true;
        DrawJoinMarks();
        Render(0);
        if (_playing) ScheduleNext();
        RefreshPlayerButtons();
    }

    private bool IsClosedWindow { get; set; }

    /// <summary>Plays on from the current frame (or stops, when not playing), with the sound in step.</summary>
    private void ScheduleNext()
    {
        _player.Stop();
        if (_frames.Count == 0 || !_playing) { PauseSound(); return; }
        if (_frameIndex >= _frames.Count - 1) Render(0);
        _clockFrom = _frameIndex;
        _frameClock.Restart();
        // Ticks twice a frame; the clock says which frame is due
        _player.Interval = TimeSpan.FromMilliseconds(Math.Max(8, 1000 / (FrameRate * _speed) / 2));
        _player.Start();
        StartSound();
    }

    private void NextFrame()
    {
        if (_frames.Count == 0 || !_playing) { _player.Stop(); return; }
        // With sound playing, the picture waits out the sound card's delay before the sound is heard
        double seconds = _frameClock.Elapsed.TotalSeconds - (_sound?.PlaybackState == NAudio.Wave.PlaybackState.Playing ? SoundDelaySeconds : 0);
        int due = _clockFrom + (int)(Math.Max(0, seconds) * FrameRate * _speed);
        if (due >= _frames.Count)
        {
            if (!_loop)
            {
                _player.Stop();
                PauseSound();
                Render(_frames.Count - 1);
                _playing = false;
                RefreshPlayerButtons();
                return;
            }
            Render(0);
            ScheduleNext();   // from the top, sound and all
            return;
        }
        if (due != _frameIndex) Render(due);
    }

    private void Render(int index)
    {
        if (_frames.Count == 0) return;
        index = Math.Clamp(index, 0, _frames.Count - 1);
        _frameIndex = index;
        StageImage.Source = _frames[index].Picture;
        _settingSlider = true;
        ScrubSlider.Value = index;
        _settingSlider = false;
        double fps = _selected?.Fps ?? 16;
        TimeText.Text = $"{index / fps:0.0} s / {(_frames.Count - 1) / fps:0.0} s";
        FrameText.Text = $"frame {index + 1} of {_frames.Count}";
    }

    private void StopPlayback()
    {
        ++_loadGeneration;   // a take still being read stays unplayed (Film it or Delete came first)
        _player.Stop();
        StopSound();
        var old = _frames;
        _frames = [];
        // The Image may still show one of these for a moment: let it go first
        if (old.Count > 0 && old.Any(f => ReferenceEquals(StageImage.Source, f.Picture))) StageImage.Source = null;
        foreach (var f in old) f.Picture.Dispose();
        PlayBadge.IsVisible = false;
        TimeText.Text = "0.0 s / 0.0 s";
        FrameText.Text = "";
        JoinMarks.Children.Clear();
    }

    private void PlayBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_frames.Count == 0) return;
        _playing = !_playing;
        if (_playing && _frameIndex >= _frames.Count - 1) Render(0);
        ScheduleNext();
        RefreshPlayerButtons();
    }

    private void StepBackBtn_Click(object? sender, RoutedEventArgs e) => Step(-1);
    private void StepFwdBtn_Click(object? sender, RoutedEventArgs e) => Step(1);

    private void Step(int by)
    {
        if (_frames.Count == 0) return;
        _playing = false;
        _player.Stop();
        PauseSound();
        Render(_frameIndex + by);
        RefreshPlayerButtons();
    }

    private void ScrubSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_settingSlider || _frames.Count == 0) return;
        _playing = false;
        _player.Stop();
        PauseSound();
        Render((int)Math.Round(e.NewValue));
        RefreshPlayerButtons();
    }

    private void LoopBtn_Click(object? sender, RoutedEventArgs e)
    {
        _loop = !_loop;
        RefreshPlayerButtons();
    }

    private void SpeedBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string t }) return;
        _speed = double.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
        if (_playing) ScheduleNext();
        RefreshSoundButton();
        RefreshPlayerButtons();
    }

    private void RefreshPlayerButtons()
    {
        bool has = _frames.Count > 0;
        PlayBtn.IsEnabled = StepBackBtn.IsEnabled = StepFwdBtn.IsEnabled = ScrubSlider.IsEnabled = has;
        PlayIcon.Data = Geometry(_playing && has ? "IconPause" : "IconPlay");
        ToolTip.SetTip(PlayBtn, _playing && has ? "Pause" : "Play");
        LoopBtn.SetValue(TextElement.ForegroundProperty, _loop ? Res("TextAccent") : Res("TextMuted"));
        LoopBtn.Background = _loop ? Res("AccentSoftBg") : Brushes.Transparent;
        ToolTip.SetTip(LoopBtn, _loop ? "Playing in a loop (click to play once)" : "Playing once (click to loop)");
        foreach (var (btn, v) in new[] { (Speed05Btn, 0.5), (Speed1Btn, 1.0), (Speed2Btn, 2.0) })
        {
            bool on = Math.Abs(v - _speed) < 0.01;
            btn.Foreground = on ? Res("TextAccent") : Res("TextMuted");
            btn.Background = on ? Res("AccentSoftBg") : Brushes.Transparent;
        }
    }

    /// <summary>Small marks on the scrub bar where clips were joined ("Keep going").</summary>
    private void DrawJoinMarks()
    {
        JoinMarks.Children.Clear();
        if (_selected is null || _selected.Joins.Count == 0 || _frames.Count < 2) return;
        double width = ScrubSlider.Bounds.Width;
        if (width <= 0) return;
        const double inset = 10;   // the slider's track starts a little in from its edges
        foreach (var j in _selected.Joins)
        {
            double x = inset + (width - 2 * inset) * j / (_frames.Count - 1);
            var mark = new Rectangle { Width = 2, Height = 14, RadiusX = 1, RadiusY = 1, Fill = Res("TextPrimary"), Opacity = 0.7 };
            Canvas.SetLeft(mark, x - 1);
            Canvas.SetTop(mark, Math.Max(0, ScrubSlider.Bounds.Height / 2 - 7));
            ToolTip.SetTip(mark, "Where the clip was continued");
            JoinMarks.Children.Add(mark);
        }
    }

    // ── Sound ───────────────────────────────────────────────────────────────
    // Clips with sound play it in step with the picture, at normal speed only (0.5x and 2x would change its pitch).

    /// <summary>Makes the sound output. Checks swap in a silent one: they must never play through the speakers.</summary>
    internal static Func<NAudio.Wave.IWavePlayer> SoundOutput { get; set; } = () => new NAudio.Wave.WaveOutEvent { DesiredLatency = 120 };

    /// <summary>How long the sound card takes before a sound is heard (about its buffer, DesiredLatency above).</summary>
    private const double SoundDelaySeconds = 0.12;

    private NAudio.Wave.IWavePlayer? _sound;
    private NAudio.Wave.RawSourceWaveStream? _soundStream;
    private int _soundBytesPerSecond = 1, _soundBlock = 4;

    /// <summary>True when the shown take has sound (the sound button shows).</summary>
    internal bool TakeHasSound => _soundStream is not null;

    /// <summary>A clip's sound, read in the background (null for a silent clip).</summary>
    private static AviClip? SoundOf(byte[] data)
    {
        try { return AviClip.IsAvi(data) && AviClip.Read(data) is { HasSound: true } clip ? new AviClip { Sound = clip.Sound, SampleRate = clip.SampleRate, Channels = clip.Channels } : null; }
        catch { return null; }
    }

    private void LoadSound(AviClip? clip)
    {
        StopSound();
        try
        {
            if (clip is { HasSound: true })
            {
                _soundStream = new NAudio.Wave.RawSourceWaveStream(new MemoryStream(clip.Sound),
                    new NAudio.Wave.WaveFormat(clip.SampleRate, 16, clip.Channels));
                _soundBytesPerSecond = clip.BytesPerSecond;
                _soundBlock = clip.Channels * 2;
            }
        }
        catch { _soundStream = null; }
        RefreshSoundButton();
    }

    /// <summary>Plays the sound from the shown frame, when it should play.</summary>
    private void StartSound()
    {
        if (_soundStream is null || !_playing || !_settings.VideoSoundPlays || Math.Abs(_speed - 1) > 0.01) { PauseSound(); return; }
        try
        {
            if (_sound is null)
            {
                _sound = SoundOutput();
                _sound.Init(_soundStream);
            }
            _sound.Stop();   // drops what it had buffered from the old place
            long at = (long)(_frameIndex / FrameRate * _soundBytesPerSecond);
            _soundStream.Position = Math.Clamp(at - at % _soundBlock, 0, _soundStream.Length);
            _sound.Play();
        }
        catch { DisposeSoundOutput(); }   // no sound device: the picture plays on its own
    }

    private void PauseSound()
    {
        try { if (_sound?.PlaybackState == NAudio.Wave.PlaybackState.Playing) _sound.Pause(); }
        catch { }
    }

    private void StopSound()
    {
        DisposeSoundOutput();
        _soundStream?.Dispose();
        _soundStream = null;
        RefreshSoundButton();
    }

    private void DisposeSoundOutput()
    {
        try { _sound?.Stop(); _sound?.Dispose(); } catch { }
        _sound = null;
    }

    private void SoundBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.VideoSoundPlays = !_settings.VideoSoundPlays;
        SaveChoices();
        if (_settings.VideoSoundPlays && _playing) StartSound(); else PauseSound();
        RefreshSoundButton();
    }

    private void RefreshSoundButton()
    {
        SoundBtn.IsVisible = _soundStream is not null;
        bool on = _settings.VideoSoundPlays;
        SoundIcon.Data = Geometry(on ? "IconSpeaker" : "IconSpeakerOff");
        SoundBtn.SetValue(TextElement.ForegroundProperty, on ? Res("TextAccent") : Res("TextMuted"));
        ToolTip.SetTip(SoundBtn, !on ? "Sound off (click to hear it)"
            : Math.Abs(_speed - 1) > 0.01 ? "Sound plays at 1x speed" : "Sound on (click to mute)");
    }
}

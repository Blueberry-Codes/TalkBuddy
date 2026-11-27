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
// library), shown one by one on a timer. Play/pause, a frame back or forward, a scrub bar with
// marks where "Keep going" joined clips, loop, and 0.5x / 1x / 2x speed.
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

    /// <summary>Decodes a take and starts playing it from the beginning.</summary>
    private async Task ShowTake(Take take)
    {
        int generation = ++_loadGeneration;
        StopPlayback();
        EmptyStage.IsVisible = false;
        StageImage.Source = take.Thumb;
        List<AnimatedFrames.Frame> frames;
        try
        {
            var data = await Task.Run(() => File.ReadAllBytes(take.Path));
            frames = await Task.Run(() => AnimatedFrames.Decode(data, (int)Math.Round(1000 / Math.Max(1, take.Fps))));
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

    private void ScheduleNext()
    {
        _player.Stop();
        if (_frames.Count == 0 || !_playing) return;
        _player.Interval = TimeSpan.FromMilliseconds(Math.Max(10, _frames[_frameIndex].DurationMs / _speed));
        _player.Start();
    }

    private void NextFrame()
    {
        _player.Stop();
        if (_frames.Count == 0) return;
        if (_frameIndex >= _frames.Count - 1)
        {
            if (!_loop) { _playing = false; RefreshPlayerButtons(); return; }
            _frameIndex = 0;
        }
        else _frameIndex++;
        Render(_frameIndex);
        ScheduleNext();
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
        _player.Stop();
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
        Render(_frameIndex + by);
        RefreshPlayerButtons();
    }

    private void ScrubSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_settingSlider || _frames.Count == 0) return;
        _playing = false;
        _player.Stop();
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
}

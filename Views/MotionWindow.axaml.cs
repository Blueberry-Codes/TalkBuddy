using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// "Bring to life": turns a finished picture into a short clip with a video model (Wan), run by the
/// built-in picture engine in its own process. Before it starts, the owner frees the graphics card
/// (stops the Lightbox's picture engine, pauses the chat model when Low VRAM is on); while it works,
/// the owner reports itself busy so chat waits. The clip is saved as an animated WebP next to the
/// Lightbox's pictures and plays here in a loop.
/// </summary>
public partial class MotionWindow : Window
{
    private readonly AppSettings _settings;
    private readonly string _sourcePath;
    private readonly Action _saveSettings;
    private readonly Func<Task> _prepareGpu;
    private readonly Action<bool> _busyChanged;
    private readonly string _generationsFolder;

    private PictureEngineHost? _engine;
    private VideoModels.Plan? _plan;
    private CancellationTokenSource? _cts;
    private double _seconds = 2;
    private string? _savedPath;
    private List<AnimatedFrames.Frame> _frames = [];
    private int _frameIndex;
    private readonly DispatcherTimer _player = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _started;
    private Bitmap? _sourceBitmap;

    public bool IsWorking => _cts is not null;

    /// <summary>Stops a clip in progress (the owner calls this when chat needs the card back).</summary>
    public void CancelWork() => _cts?.Cancel();

    public MotionWindow() : this(new AppSettings(), "", () => { }, () => Task.CompletedTask, _ => { }, "") { }

    public MotionWindow(AppSettings settings, string sourcePath, Action saveSettings, Func<Task> prepareGpu,
        Action<bool> busyChanged, string generationsFolder)
    {
        InitializeComponent();
        _settings = settings;
        _sourcePath = sourcePath;
        _saveSettings = saveSettings;
        _prepareGpu = prepareGpu;
        _busyChanged = busyChanged;
        _generationsFolder = generationsFolder;
        WorkingOrb.Animate = Motion.Enabled;
        _player.Tick += (_, _) => NextFrame();
        _clock.Tick += (_, _) => ElapsedText.Text = Elapsed();
        Opened += (_, _) => Prepare();
        // Back from the online helper: look again, so freshly downloaded files count
        Activated += (_, _) => { if (_awaitingHelperFiles && !IsWorking) { _awaitingHelperFiles = false; Prepare(); } };
        Closing += (_, _) => _cts?.Cancel();
        Closed += (_, _) => Cleanup();
    }

    // ── Setup ───────────────────────────────────────────────────────────────

    /// <summary>Asks the online helper for helper files (download ids, the model they're for); null hides the Get button.</summary>
    public Action<IReadOnlyList<string>, string>? GetHelperFilesRequested { get; set; }
    private bool _awaitingHelperFiles;

    private void Prepare()
    {
        GetFilesBtn.IsVisible = false;
        GoBtn.IsEnabled = true;
        try
        {
            if (File.Exists(_sourcePath))
            {
                _sourceBitmap = new Bitmap(_sourcePath);
                StageImage.Source = _sourceBitmap;
            }
        }
        catch { }

        if (PictureEngineHost.FindServer() is null)
        {
            Block("Bring to life needs the built-in picture engine. The online helper can install it (Picture engine).");
            return;
        }
        // Bring to life runs Wan models only, so the Video Studio's last model counts only when it's one (it may be LTX)
        var models = VideoModels.Find(_settings).Where(VideoModels.IsWan).ToList();
        var pick = models.FirstOrDefault(m => string.Equals(Path.GetFileName(m), _settings.LastVideoModelName, StringComparison.OrdinalIgnoreCase))
                   ?? models.FirstOrDefault();
        if (pick is null)
        {
            Block($"No video model yet. Put a Wan model (for example Wan2.2-TI2V-5B, about 5 GB) in {VideoModels.Folder(_settings)}.");
            return;
        }
        _plan = VideoModels.PlanFor(pick, _settings);
        if (_plan is null) { Block($"TalkBuddy doesn't know how to run {Path.GetFileName(pick)} yet (it knows Wan models so far)."); return; }
        if (!_plan.Ready)
        {
            Block($"{_plan.Family} also needs {_plan.Missing}.");
            if (_plan.MissingIds.Count > 0 && GetHelperFilesRequested is not null)
            {
                GetFilesText.Text = _plan.MissingIds.Count == 1 ? "Get the missing file" : "Get the missing files";
                GetFilesBtn.IsVisible = true;
            }
            return;
        }
        ModelNote.Text = $"{_plan.Family}. A 2-second clip takes about a minute and a half on a card like an RTX 5070.";
        MotionPrompt.Focus();
    }

    private void GetFilesBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_plan is not { MissingIds.Count: > 0 } plan || GetHelperFilesRequested is null) return;
        _awaitingHelperFiles = true;
        GetHelperFilesRequested.Invoke(plan.MissingIds, Path.GetFileNameWithoutExtension(plan.ModelPath));
        ModelNote.Text = "The online helper is opening with the missing files ready. Press Download in each window there; "
                       + "come back here when they're done and Bring to life picks them up.";
    }

    private void Block(string why)
    {
        ModelNote.Text = why;
        GoBtn.IsEnabled = false;
    }

    private void Len_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || IsWorking) return;
        _seconds = double.Parse((string)b.Tag!, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var btn in new[] { Len2, Len3, Len5 })
            btn.Theme = (Avalonia.Styling.ControlTheme?)this.FindResource(ReferenceEquals(btn, b) ? "HearthChipOn" : "HearthPill");
    }

    // ── Bringing it to life ─────────────────────────────────────────────────

    private async void GoBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (IsWorking) { _cts!.Cancel(); GoText.Text = "Stopping…"; GoBtn.IsEnabled = false; return; }
        if (_plan is null) return;
        var prompt = MotionPrompt.Text?.Trim() ?? "";
        if (prompt.Length == 0) { StatusText.Text = "Describe what should happen first, for example \"she smiles and waves\"."; MotionPrompt.Focus(); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StopPlayback();
        StageImage.Source = _sourceBitmap;
        SetWorking(true);
        _busyChanged(true);
        try
        {
            StageText.Text = "Making room on the graphics card…";
            await _prepareGpu();
            ct.ThrowIfCancellationRequested();

            StageText.Text = "Starting the engine…";
            _engine ??= new PictureEngineHost();
            await _engine.StartAsync(new PictureModelFiles(_plan.ModelPath, DiffusionOnly: true, Vae: _plan.Vae, T5xxl: _plan.TextEncoder), ct);

            var (srcW, srcH) = ImageGenService.ReadImageSize(_sourcePath) ?? (1024, 1024);
            var (w, h) = VideoModels.SizeFor(srcW, srcH, _plan.LongSide);
            int frames = VideoModels.FramesFor(_seconds, _plan);
            var init = await Task.Run(() =>
            {
                var img = ImageGenService.LoadHpphImage(_sourcePath, w, h) ?? throw new InvalidOperationException("Couldn't open the picture.");
                return Convert.ToBase64String(ImageGenService.ToPng(img));
            }, ct);

            var request = new JsonObject
            {
                ["prompt"] = prompt,
                ["negative_prompt"] = "static, frozen, blurry, low quality, distorted, deformed, extra limbs, flickering",
                ["init_image"] = init,
                ["width"] = w, ["height"] = h, ["seed"] = -1,
                ["video_frames"] = frames, ["fps"] = _plan.Fps,
                ["output_format"] = "webp",
                ["sample_params"] = new JsonObject
                {
                    ["sample_method"] = "euler",
                    ["sample_steps"] = _plan.Steps,
                    ["flow_shift"] = _plan.FlowShift,
                    ["guidance"] = new JsonObject { ["txt_cfg"] = _plan.Cfg },
                },
            };
            _settings.LastVideoModelName = Path.GetFileName(_plan.ModelPath);
            _saveSettings();

            var result = await _engine.GenerateVideoAsync(request, ct,
                progress: (step, total) => Dispatcher.UIThread.Post(() =>
                {
                    WorkProgress.IsIndeterminate = false;
                    WorkProgress.Value = step / (double)total;
                    StageText.Text = $"Bringing it to life… step {step} of {total}";
                }),
                stage: line => Dispatcher.UIThread.Post(() =>
                {
                    if (line.StartsWith("Painting", StringComparison.Ordinal)) return;   // the step counter says more
                    StageText.Text = line.StartsWith("Developing", StringComparison.Ordinal) ? "Developing the frames…" : line;
                    if (!line.StartsWith("Painting", StringComparison.Ordinal)) WorkProgress.IsIndeterminate = Motion.Enabled;
                }));

            _savedPath = await Task.Run(() => Save(result, prompt), CancellationToken.None);
            var decoded = await Task.Run(() => AnimatedFrames.Decode(result.Data, (int)Math.Round(1000 / Math.Max(1, result.Fps))), CancellationToken.None);
            Play(decoded, result);
            StatusText.Text = $"Done in {Elapsed()}. Saved as {Path.GetFileName(_savedPath)}.";
            ShowFileBtn.IsVisible = true;
        }
        catch (OperationCanceledException) { StatusText.Text = "Stopped."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetWorking(false);
            _busyChanged(false);
        }
    }

    private string Save(PictureEngineHost.VideoResult result, string prompt)
    {
        Directory.CreateDirectory(_generationsFolder);
        var slug = Regex.Replace(prompt.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('_');
        var ext = result.MimeType switch { "video/webm" => "webm", "video/x-msvideo" => "avi", _ => "webp" };
        var path = Path.Combine(_generationsFolder, $"talkbuddy_video_{DateTime.Now:yyyyMMdd_HHmmss}_{slug}.{ext}");
        File.WriteAllBytes(path, result.Data);
        return path;
    }

    // ── Playback ────────────────────────────────────────────────────────────

    private bool _closed;

    private void Play(List<AnimatedFrames.Frame> frames, PictureEngineHost.VideoResult result)
    {
        if (_closed)
        {
            foreach (var f in frames) f.Picture.Dispose();
            return;
        }
        StopPlayback();
        if (frames.Count == 0) { StatusText.Text = "The clip was saved, but TalkBuddy couldn't play it here."; return; }
        _frames = frames;
        _frameIndex = 0;
        PlayBadgeText.Text = $"{frames.Count} frames · {frames.Count / Math.Max(1, result.Fps):0.0} s · playing in a loop";
        PlayBadge.IsVisible = true;
        NextFrame();
    }

    private void NextFrame()
    {
        _player.Stop();
        if (_frames.Count == 0) return;
        var frame = _frames[_frameIndex];
        StageImage.Source = frame.Picture;
        _frameIndex = (_frameIndex + 1) % _frames.Count;
        _player.Interval = TimeSpan.FromMilliseconds(Math.Max(16, frame.DurationMs));
        _player.Start();
    }

    private void StopPlayback()
    {
        _player.Stop();
        foreach (var f in _frames) f.Picture.Dispose();
        _frames = [];
        PlayBadge.IsVisible = false;
    }

    // ── Bits ────────────────────────────────────────────────────────────────

    private void SetWorking(bool working)
    {
        WorkingVeil.IsVisible = working;
        WorkingOrb.Mood = working ? OrbMood.Thinking : OrbMood.Idle;
        WorkProgress.IsIndeterminate = working && Motion.Enabled;
        WorkProgress.Value = 0;
        MotionPrompt.IsEnabled = !working;
        GoBtn.IsEnabled = true;
        GoText.Text = working ? "Stop" : "Bring to life";
        GoIcon.Data = (Avalonia.Media.Geometry?)this.FindResource(working ? "IconStop" : "IconPlay");
        if (working) { StatusText.Text = ""; ShowFileBtn.IsVisible = false; _started = DateTime.UtcNow; ElapsedText.Text = "0:00"; _clock.Start(); }
        else _clock.Stop();
    }

    private string Elapsed()
    {
        var t = DateTime.UtcNow - _started;
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private void ShowFileBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_savedPath is null || !File.Exists(_savedPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_savedPath}\"") { UseShellExecute = true }); } catch { }
    }

    private void Cleanup()
    {
        _closed = true;
        _clock.Stop();
        StopPlayback();
        _engine?.Dispose();
        _engine = null;
        StageImage.Source = null;
        _sourceBitmap?.Dispose();
    }
}

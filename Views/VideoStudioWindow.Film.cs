using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Video Studio's filming: makes room on the graphics card (the owner pauses chat and stops the
// Lightbox's engine), starts the picture engine with the model's files, sends one video job and
// shows its stages and steps, then saves the take (animated WebP + recipe) and plays it.
// Keep going films from the take's last frame and joins the new part on.
public partial class VideoStudioWindow
{
    private PictureEngineHost? _engine;

    /// <summary>Set by measurements to force tiles on or off; null = the rule below.</summary>
    internal static bool? TilesForChecks { get; set; }

    /// <summary>
    /// Develop the frames in tiles: always with Wan's VAE, else for heavy clips. Whole, Wan's frames take the card to its
    /// limit and past it the driver lends system memory: FastWan HD 5 s spent 19 minutes developing on the RTX 5070, 2.5 in
    /// tiles (2026-12-11, engine 1206; the frames differ by under 1 of 255). At Standard 3 s tiles cost 3 to 4 s and peak at
    /// 5.3 GB instead of 11.8, room a smaller card, a chat model or a game needs. Engine 1127 is quicker in tiles too (HD 1 s
    /// 214 s against 276). The engine's 256 px tiles are the right size: 512 px saved 10% at HD for 2 GB more, 768 px hit
    /// the card's limit. Other families' VAEs aren't measured.
    /// </summary>
    internal static bool DevelopInTiles(int width, int height, int frames, VideoModels.Model model) =>
        TilesForChecks ?? (model.IsWan || VideoModels.IsHeavy(width, height, frames, model.Family.FrameStep));
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _started;

    /// <summary>True while a clip is being made.</summary>
    public bool IsWorking => _cts is not null;

    /// <summary>Stops a clip in progress.</summary>
    public void CancelWork() => _cts?.Cancel();

    private async void FilmBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (IsWorking)
        {
            _cts!.Cancel();
            FilmText.Text = "Stopping…";
            FilmBtn.IsEnabled = false;
            return;
        }

        var model = CurrentModel;
        if (model is null) { SetStatus(NeedModelText.Text ?? "No video model can make this kind of clip yet."); return; }
        var setup = VideoModels.SetupFor(model, _settings);
        if (!setup.Ready) { SetStatus($"{model.Name} also needs {setup.Missing}."); return; }
        if (PictureEngineHost.FindServer() is null) { SetStatus("Video needs the built-in picture engine. The online helper can install it (Picture engine)."); return; }
        if (_gpuBusyReason() is { } busy) { SetStatus(busy); return; }

        var prompt = (PromptBox.Text ?? "").Trim();
        switch (_mode)
        {
            case "describe" when prompt.Length == 0:
                SetStatus("Describe what happens first, for example \"a paper lantern drifts up over a lake at dusk\".");
                PromptBox.Focus(); return;
            case "keep" when prompt.Length == 0:
                SetStatus("Say what happens next first, for example \"the lantern rises and the first stars come out\".");
                PromptBox.Focus(); return;
            case "keep" when _selected is null:
                SetStatus("Pick a take to continue first (in Takes, choose Keep going)."); return;
            case "keep" when _selected.Enhanced:
                SetStatus($"Take {_selected.N} was enhanced, so it's too big to film more of. Continue the take it was made from, then enhance that."); return;
            case "picture" when _startPicture is null || !File.Exists(_startPicture):
                SetStatus("Choose a picture first: click one in the album on the left, or open one with the + button."); return;
            case "firstlast" when _firstPicture is null || _lastPicture is null || !File.Exists(_firstPicture) || !File.Exists(_lastPicture):
                SetStatus("Pick both pictures first: click First, choose a picture in the album, then do the same for Last."); return;
        }
        bool typedWords = prompt.Length > 0;
        if (!typedWords) prompt = "gentle, natural motion";

        var (w, h) = TargetSize();
        int addFrames = FramesForChoice();
        int steps = Steps();
        var fast = ActiveSpeedUp();
        double cfg = fast is not null ? 1.0 : model.Cfg;
        long seed = long.TryParse(SeedBox.Text?.Trim(), out var typed) && typed > 0 ? typed : Random.Shared.NextInt64(1, int.MaxValue);
        var mode = _mode;
        var baseTake = mode == "keep" ? _selected : null;
        var styles = _chosen.Where(c => c.Style.Fits(model)).ToList();
        string? startPicture = mode == "picture" ? _startPicture : mode == "firstlast" ? _firstPicture : null;
        string? endPicture = mode == "firstlast" ? _lastPicture : null;
        var negative = NegBox.Text?.Trim() ?? "";
        SaveChoices();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StopPlayback();
        SetWorking(true);
        _busyChanged(true);
        try
        {
            // Prompt enhancement (Settings, Pictures): the chat model writes a detailed description first, before the
            // card is cleared for filming (the main window wakes the chat model if an earlier take rested it)
            string filmWith = prompt;
            VideoDescription? described = null;
            string? wordsNote = null;
            if (typedWords && VideoPromptWriter.IsOn(_settings.PictureEnhancement) && DescribeRequested is { } describe)
            {
                if (VideoPromptWriter.AlreadyDetailed(prompt))
                    wordsNote = "Your description is already detailed, so it was filmed as written.";
                else
                {
                    StageText.Text = "Writing a detailed description…";
                    described = await describe(DescribeRequestFor(mode, prompt, baseTake, startPicture, endPicture), ShowStage, ct);
                    if (described.Text is { Length: > 0 } text) filmWith = text;
                    else
                    {
                        wordsNote = $"Filmed from your own words: {described.Note ?? "no description was written"}.";
                        described = null;
                    }
                }
                ct.ThrowIfCancellationRequested();
            }

            StageText.Text = "Making room on the graphics card…";
            await _prepareGpu();
            ct.ThrowIfCancellationRequested();

            StageText.Text = "Starting the engine…";
            // The engine lets go of its card copies of the weights as soon as a take ends. Kept for a minute, the ~7 GB
            // LTX-2.3 left there starved the next take's Gemma (2026-11-27); a model that fits copies back in a moment.
            _engine ??= new PictureEngineHost { IdleReleaseSeconds = 0 };
            // LTX-2.3 with its sound VAE makes a soundtrack too: the engine hands that back in an AVI (JPEG frames and sound)
            bool withSound = _settings.VideoSound && setup.Sound.Length > 0;
            await _engine.StartAsync(setup.Files(_settings.LoraModelsFolder, withSound), ct);

            // The pictures it starts (and ends) from, cropped to the clip's shape
            string? init = null, end = null;
            if (baseTake is not null)
            {
                var png = await Task.Run(() => AnimatedFrames.LastFramePng(File.ReadAllBytes(baseTake.Path)), ct)
                          ?? throw new InvalidOperationException("TalkBuddy couldn't read the last frame of that take.");
                init = Convert.ToBase64String(png);
            }
            else if (startPicture is not null)
                init = await Task.Run(() => FitPngBase64(startPicture, w, h), ct);
            if (endPicture is not null)
                end = await Task.Run(() => FitPngBase64(endPicture, w, h), ct);

            // The family's own frame rate and the model's flow shift (Wan 16 fps and 3.0, HunyuanVideo 9 or 7; LTX and LingBot let the engine choose)
            var sample = new JsonObject
            {
                ["sample_method"] = fast is null ? model.SampleMethod : "euler",
                ["sample_steps"] = steps,
                ["guidance"] = new JsonObject { ["txt_cfg"] = cfg },
            };
            // A distilled model's own schedule (FastWan) stands in for the flow shift
            if (fast is null && model.Sigmas is { } sigmas && steps == model.Steps)
                sample["custom_sigmas"] = new JsonArray(sigmas.Select(v => (JsonNode)v).ToArray());
            else if (model.FlowShift > 0) sample["flow_shift"] = model.FlowShift;
            var request = new JsonObject
            {
                ["prompt"] = filmWith,
                ["negative_prompt"] = negative,
                ["width"] = w, ["height"] = h, ["seed"] = seed,
                ["video_frames"] = addFrames, ["fps"] = model.Family.Fps,
                ["output_format"] = withSound ? "avi" : "webp",
                ["sample_params"] = sample,
            };
            if (init is not null) request["init_image"] = init;
            if (end is not null) request["end_image"] = end;
            // Frames are developed in tiles (the engine's 256 px default), see DevelopInTiles
            if (DevelopInTiles(w, h, addFrames, model))
                request["vae_tiling_params"] = new JsonObject { ["enabled"] = true };
            if (styles.Count > 0)
            {
                var loras = new JsonArray();
                foreach (var (style, strength) in styles)
                {
                    loras.Add(new JsonObject { ["path"] = style.File.Replace('\\', '/'), ["multiplier"] = strength });
                    if (model.HighNoisePath.Length > 0 && style.HighNoiseFile.Length > 0)
                        loras.Add(new JsonObject { ["path"] = style.HighNoiseFile.Replace('\\', '/'), ["multiplier"] = strength, ["is_high_noise"] = true });
                }
                request["lora"] = loras;
            }

            Task<PictureEngineHost.VideoResult> FilmOnce() => _engine.GenerateVideoAsync(request, ct,
                progress: (step, total) => Dispatcher.UIThread.Post(() =>
                {
                    WorkProgress.IsIndeterminate = false;
                    WorkProgress.Value = step / (double)Math.Max(1, total);
                    StageText.Text = $"Filming… step {step} of {total}";
                }),
                stage: line => Dispatcher.UIThread.Post(() =>
                {
                    if (line.StartsWith("Painting", StringComparison.Ordinal)) return;   // the step counter says more
                    StageText.Text = line switch
                    {
                        _ when line.StartsWith("Developing", StringComparison.Ordinal) => "Developing the frames… (the longest part)",
                        _ when line.StartsWith("Loading", StringComparison.Ordinal) => "Loading the video model (the first clip takes longest)…",
                        _ when line.StartsWith("Reading the photo", StringComparison.Ordinal) => "Reading the picture…",
                        _ => line,
                    };
                    WorkProgress.IsIndeterminate = Motion.Enabled;
                }));

            // Ran short of graphics memory: once, start the engine fresh (an empty card) and try again
            PictureEngineHost.VideoResult result;
            try { result = await FilmOnce(); }
            catch (PictureEngineMemoryException) when (!ct.IsCancellationRequested)
            {
                StageText.Text = "The graphics card ran short of room. Starting the engine fresh and trying again…";
                WorkProgress.IsIndeterminate = Motion.Enabled;
                _engine.Stop();
                await _engine.StartAsync(setup.Files(_settings.LoraModelsFolder, withSound), ct);
                try { result = await FilmOnce(); }
                catch (PictureEngineMemoryException)
                {
                    throw new InvalidOperationException("This clip didn't fit in your graphics card's memory, even after a fresh start. "
                        + "Try a shorter or smaller clip, or close programs that use the graphics card (games, videos in a browser).");
                }
            }

            var data = result.Data;
            var joins = new System.Collections.Generic.List<int>();
            if (baseTake is not null)
            {
                StageText.Text = "Joining it on…";
                var first = await Task.Run(() => File.ReadAllBytes(baseTake.Path), CancellationToken.None);
                data = await Task.Run(() => AnimatedFrames.Join(first, result.Data, (int)Math.Round(1000 / Math.Max(1, result.Fps))), CancellationToken.None);
                joins.AddRange(baseTake.Joins);
                joins.Add(Math.Max(1, baseTake.Frames) - 1);
            }

            int n = _nextTakeNumber++;
            var path = await Task.Run(() => SaveClip(data, prompt), CancellationToken.None);
            var thumb = await Task.Run(() => AnimatedFrames.FirstFrameThumb(path, 160), CancellationToken.None);
            var styleUses = styles.Select(s => new VideoStyleUse(s.Style.File, s.Style.Name, s.Strength)).ToList();
            int frames = baseTake is not null ? Math.Max(1, baseTake.Frames) + result.FrameCount - 1 : result.FrameCount;
            WriteRecipe(path, new VideoRecipe(mode, prompt, negative, model.FileName, seed, w, h, frames, result.Fps, steps, cfg,
                styleUses, startPicture, endPicture, baseTake?.Path, DateTime.Now, described?.Text, described?.By));

            var take = new Take
            {
                Path = path, N = n, Mode = mode, Prompt = prompt, Width = w, Height = h, Frames = frames, Fps = result.Fps > 0 ? result.Fps : model.Family.Fps,
                Seed = seed, Styles = styleUses, ContinuesN = baseTake?.N ?? 0, Joins = joins, Thumb = thumb,
                Description = described?.Text, DescribedBy = described?.By,
            };
            _takes.Add(take);
            _settings.LastVideoModelName = model.FileName;
            SaveChoices();
            _playing = true;
            SelectTake(take);
            SetStatus(wordsNote is null ? $"Take {n} saved as {Path.GetFileName(path)}. Done in {Elapsed()}." : $"Take {n} saved in {Elapsed()}. {wordsNote}");
        }
        catch (OperationCanceledException) { SetStatus("Stopped. Nothing was saved."); RestoreStage(); }
        catch (Exception ex) { SetStatus(ex.Message); RestoreStage(); }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetWorking(false);
            _busyChanged(false);
            RefreshAlbum();
        }
    }

    /// <summary>What the description writer is told about this clip: the words, the kind of clip and what it starts from.</summary>
    private VideoDescribeRequest DescribeRequestFor(string mode, string words, Take? baseTake, string? startPicture, string? endPicture) => new(
        words, mode, _seconds,
        Before: baseTake is null ? null : baseTake.Description ?? (baseTake.Prompt.Length > 0 ? baseTake.Prompt : null),
        StartPicture: PictureWords(startPicture), EndPicture: PictureWords(endPicture));

    /// <summary>The words a Lightbox picture was painted from, or null (a photo, a last frame).</summary>
    private static string? PictureWords(string? path) =>
        path is not null && ImageGenWindow.ReadRecipe(path) is { Prompt.Length: > 0 } r ? r.Prompt : null;

    private void ShowStage(string line)
    {
        if (Dispatcher.UIThread.CheckAccess()) StageText.Text = line;
        else Dispatcher.UIThread.Post(() => StageText.Text = line);
    }

    // Back to the take that was showing before a clip failed or was stopped
    private void RestoreStage()
    {
        if (_selected is not null) _ = ShowTake(_selected);
        else { StageImage.Source = null; EmptyStage.IsVisible = true; }
    }

    private void SetWorking(bool working)
    {
        WorkingVeil.IsVisible = working;
        WorkingOrb.Mood = working ? OrbMood.Thinking : OrbMood.Idle;
        WorkProgress.IsIndeterminate = working && Motion.Enabled;
        WorkProgress.Value = 0;
        EmptyStage.IsVisible = !working && _selected is null;
        PromptBox.IsEnabled = !working;
        foreach (var tab in new[] { DescribeTab, PictureTab, FirstLastTab, KeepTab }) tab.IsEnabled = !working;
        if (working) { _started = DateTime.UtcNow; ElapsedText.Text = "0:00"; _clock.Start(); SetStatus(""); }
        else _clock.Stop();
        RefreshFilmButton();
    }

    private string Elapsed()
    {
        var t = DateTime.UtcNow - _started;
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private string SaveClip(byte[] data, string prompt)
    {
        Directory.CreateDirectory(AlbumFolder);
        var slug = Regex.Replace(prompt.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('_');
        // A clip with sound stays the engine's AVI (it plays with sound in Windows' own players too); a silent one is WebP
        var ext = AviClip.IsAvi(data) ? "avi" : "webp";
        var path = Path.Combine(AlbumFolder, $"talkbuddy_video_{DateTime.Now:yyyyMMdd_HHmmss}_{slug}.{ext}");
        File.WriteAllBytes(path, data);
        return path;
    }

    private static void WriteRecipe(string clipPath, VideoRecipe recipe)
    {
        try { File.WriteAllText(RecipePathFor(clipPath), JsonSerializer.Serialize(recipe, RecipeJson)); }
        catch { /* the clip is what matters; a missing recipe only loses the words */ }
    }

    /// <summary>
    /// A picture as a PNG of exactly <paramref name="w"/> × <paramref name="h"/>: turned upright,
    /// cropped from the middle to the clip's shape (never squashed), then resized.
    /// </summary>
    internal static string FitPngBase64(string path, int w, int h)
    {
        using var src = ImageGenService.DecodeOriented(path) ?? throw new InvalidOperationException($"Couldn't open {Path.GetFileName(path)}.");
        double k = Math.Max(w / (double)src.Width, h / (double)src.Height);
        int cw = Math.Min(src.Width, (int)Math.Round(w / k)), ch = Math.Min(src.Height, (int)Math.Round(h / k));
        var crop = new SKRectI((src.Width - cw) / 2, (src.Height - ch) / 2, (src.Width - cw) / 2 + cw, (src.Height - ch) / 2 + ch);
        using var cropped = new SKBitmap(cw, ch);
        if (!src.ExtractSubset(cropped, crop)) throw new InvalidOperationException("Couldn't crop the picture.");
        using var sized = cropped.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKCubicResampler.Mitchell))
                          ?? throw new InvalidOperationException("Couldn't resize the picture.");
        using var image = SKImage.FromBitmap(sized);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return Convert.ToBase64String(png.ToArray());
    }
}

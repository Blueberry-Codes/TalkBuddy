using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// "Enhance" on a take: RelayVSR makes every frame bigger with real new detail (ClipEnhancer), keeping the take's
// sound. The result is a new take beside the old one, as filming makes one; the Film button is its Stop.
public partial class VideoStudioWindow
{
    /// <summary>How much new detail the menu offers (RelayVSR's "detail", shared with the Lightbox's Enhance slider).</summary>
    private static readonly (string Text, double Detail)[] DetailChoices =
        [("A little new detail", 0.4), ("Some new detail", 0.7), ("All the new detail it can add", 1.0)];

    /// <summary>Done when the last Enhance has finished (the checks wait on it).</summary>
    internal Task EnhanceDone { get; private set; } = Task.CompletedTask;

    /// <summary>The Enhance pill's menu: the sizes this take can be made, how much detail, or what Enhance still needs.</summary>
    internal MenuFlyout EnhanceMenu(Take take)
    {
        var menu = new MenuFlyout();
        void Note(string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false });
        MenuItem Add(string text, Action act, string? name = null)
        {
            var item = new MenuItem { Header = text, Name = name };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
            return item;
        }

        if (ClipEnhancer.WhyCantRun() is { } why) { Note(why); return menu; }
        if (PictureEnhancer.Find(_settings) is not { } pair)
        {
            Note($"Enhance needs RelayVSR ({PictureEnhancer.DownloadSize}), the same files as the Lightbox's Enhance.");
            var missing = PictureEnhancer.MissingHalf(_settings);
            if (missing.Length > 0) Note(missing);
            if (GetHelperFilesRequested is { } get)
                Add("Get RelayVSR", () => get(PictureEnhancer.DownloadIds, "Enhance"), "GetRelayVsrItem");
            return menu;
        }
        var factors = ClipEnhancer.FactorsFor(pair, take.Width, take.Height);
        if (factors.Count == 0) { Note($"This take is already big ({take.Width} × {take.Height}). Enhance makes clips up to {ClipEnhancer.LargestSide} px across."); return menu; }
        foreach (var f in factors)
            Add($"{(f == 2 ? "Twice" : "Four times")} as big  ·  {take.Width * f} × {take.Height * f}",
                () => EnhanceDone = EnhanceTakeAsync(take, f), f == 2 ? "EnhanceTwiceItem" : "EnhanceFourItem");
        menu.Items.Add(new Separator());
        double now = _settings.ImageEnhanceDetail;
        var nearest = DetailChoices.MinBy(c => Math.Abs(c.Detail - now));
        foreach (var (text, detail) in DetailChoices)
        {
            var item = new MenuItem { Header = text, ToggleType = MenuItemToggleType.Radio, IsChecked = detail == nearest.Detail };
            item.Click += (_, _) => { _settings.ImageEnhanceDetail = detail; _saveSettings(); };
            menu.Items.Add(item);
        }
        Note("It becomes a new take. This one stays as it is.");
        return menu;
    }

    /// <summary>Makes <paramref name="take"/> <paramref name="factor"/> times as big with new detail, as a new take.</summary>
    internal async Task EnhanceTakeAsync(Take take, int factor)
    {
        if (IsWorking) { SetStatus("Already busy: wait for it to finish, or press Stop."); return; }
        if (PictureEnhancer.Find(_settings) is not { } pair) { SetStatus($"Enhance needs RelayVSR ({PictureEnhancer.DownloadSize})."); return; }
        if (!File.Exists(take.Path)) { SetStatus("That take's file isn't there any more."); return; }
        if (_gpuBusyReason() is { } busy) { SetStatus(busy); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StopPlayback();
        SetWorking(true);
        _busyChanged(true);
        try
        {
            StageText.Text = "Making room on the graphics card…";
            await _prepareGpu();
            _engine?.Stop();   // RelayVSR runs on its own and needs the whole card
            ct.ThrowIfCancellationRequested();

            var path = EnhancedPath(take, factor);
            var progress = new Progress<(double Fraction, string Stage)>(p =>
            {
                WorkProgress.IsIndeterminate = false;
                WorkProgress.Value = p.Fraction;
                StageText.Text = p.Stage;
            });
            var made = await ClipEnhancer.EnhanceAsync(take.Path, pair, factor, _settings.ImageEnhanceDetail, path, progress, ct);

            var thumb = await Task.Run(() => AnimatedFrames.FirstFrameThumb(path, 160), CancellationToken.None);
            var recipe = ReadRecipe(take.Path);
            WriteRecipe(path, new VideoRecipe("enhance", take.Prompt, recipe?.NegativePrompt ?? "", recipe?.Model ?? "", take.Seed,
                made.Width, made.Height, made.Frames, made.Fps, recipe?.Steps ?? 0, recipe?.Cfg ?? 0, take.Styles,
                recipe?.StartPicture, recipe?.EndPicture, recipe?.ContinuesClip, DateTime.Now, take.Description, take.DescribedBy,
                EnhancedFrom: take.Path, EnhanceFactor: factor));
            var enhanced = new Take
            {
                Path = path, N = _nextTakeNumber++, Mode = "enhance", Prompt = take.Prompt, Width = made.Width, Height = made.Height,
                Frames = made.Frames, Fps = made.Fps, Seed = take.Seed, Styles = take.Styles, ContinuesN = take.N, Joins = take.Joins,
                Thumb = thumb, Description = take.Description, DescribedBy = take.DescribedBy, EnhanceFactor = factor,
            };
            _takes.Add(enhanced);
            _playing = true;
            SelectTake(enhanced);
            SetStatus($"Take {enhanced.N} saved: Take {take.N} {(factor == 2 ? "twice" : "four times")} as big, with new detail. Done in {Elapsed()}.");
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

    // talkbuddy_video_<now>_<words>_enhanced_2x.avi, beside the takes in the album
    private string EnhancedPath(Take take, int factor)
    {
        Directory.CreateDirectory(AlbumFolder);
        // The take's words, else the words in its file name (an album clip without a recipe), without an earlier "_enhanced_2x"
        var words = take.Prompt.Length > 0 ? take.Prompt
            : Regex.Replace(Path.GetFileNameWithoutExtension(take.Path), @"^talkbuddy_video_\d{8}_\d{6}_?|_enhanced_\dx(_\d+)?$", "");
        var slug = Regex.Replace(words.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('_');
        var stem = $"talkbuddy_video_{DateTime.Now:yyyyMMdd_HHmmss}{(slug.Length > 0 ? "_" + slug : "")}_enhanced_{factor}x";
        var path = Path.Combine(AlbumFolder, stem + ".avi");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(AlbumFolder, $"{stem}_{n}.avi");
        return path;
    }
}

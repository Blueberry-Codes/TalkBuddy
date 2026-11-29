using TalkBuddy.Helpers;
using TalkBuddy.Views;

namespace TalkBuddy.Services;

/// <summary>
/// "Save as MP4": a Video Studio clip (an animated WebP, or an AVI with sound) as the MP4 phones and websites
/// play, sound and all. The frames are read one at a time from the clip and handed to <see cref="Mp4Writer"/>.
/// </summary>
public static class ClipExport
{
    /// <summary>MP4s are made with Windows' own Media Foundation, so only on Windows.</summary>
    public static bool Available => OperatingSystem.IsWindows();

    /// <summary>The clip's frame rate: from its recipe, an AVI's header, or a WebP's first frame; else 16.</summary>
    public static double FpsOf(string clipPath)
    {
        if (VideoStudioWindow.ReadRecipe(clipPath)?.Fps is double fromRecipe and > 0) return fromRecipe;
        if (AviClip.ReadFps(clipPath) is { } fromAvi) return fromAvi;
        try
        {
            using var codec = SkiaSharp.SKCodec.Create(clipPath);
            int ms = codec?.FrameInfo is { Length: > 0 } info ? info[0].Duration : 0;
            if (ms > 0) return Tidy(1000.0 / ms);
        }
        catch { }
        return 16;
    }

    /// <summary>
    /// A WebP keeps frame times in whole milliseconds (16 fps is stored as 63 ms, which reads back as 15.87): a rate
    /// within 2% of a whole number is that number.
    /// </summary>
    public static double Tidy(double fps) => Math.Abs(fps - Math.Round(fps)) <= Math.Round(fps) * 0.02 ? Math.Round(fps) : fps;

    /// <summary>Writes <paramref name="clipPath"/> as an MP4 at <paramref name="mp4Path"/>; progress goes 0 to 1.</summary>
    public static Task ExportAsync(string clipPath, string mp4Path, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MP4s are made with Windows' own video maker.");
        return Task.Run(() =>
        {
            var data = File.ReadAllBytes(clipPath);
            double fps = FpsOf(clipPath);
            Mp4Writer.Sound? sound = null;
            int width, height, total;
            if (AviClip.IsAvi(data))
            {
                var clip = AviClip.Read(data);
                fps = clip.Fps > 0 ? clip.Fps : fps;
                if (clip.HasSound) sound = new Mp4Writer.Sound(clip.Sound, clip.SampleRate, clip.Channels);
                (width, height, total) = (clip.Width, clip.Height, clip.Frames.Count);
                if (width <= 0 || height <= 0)
                {
                    using var first = SkiaSharp.SKBitmap.Decode(clip.Frames[0]);
                    (width, height) = (first.Width, first.Height);
                }
            }
            else
            {
                using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(data)) ?? throw new InvalidDataException("TalkBuddy can't read that clip.");
                (width, height, total) = (codec.Info.Width, codec.Info.Height, Math.Max(1, codec.FrameCount));
            }
            Mp4Writer.Write(mp4Path, width, height, fps, AnimatedFrames.EachFrame(data), sound,
                done => progress?.Report(Math.Min(1, done / (double)total)), ct);
        }, ct);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace TalkBuddy.Helpers;

/// <summary>
/// Turns an animated picture (the picture engine's animated WebP videos, or a GIF) into frames that
/// an Image control can play with a timer. Uses SkiaSharp, which Avalonia already ships, so playing
/// a clip needs no video library.
/// </summary>
public static class AnimatedFrames
{
    public sealed record Frame(Bitmap Picture, int DurationMs);

    /// <summary>Decodes every frame (each composed over the frames it builds on). Empty if unreadable.</summary>
    public static List<Frame> Decode(byte[] data, int fallbackDurationMs = 62)
    {
        // Frame by frame, keeping only the previous raw frame (a long HD clip would need hundreds of MB otherwise)
        var frames = new List<Frame>();
        using var codec = SKCodec.Create(new MemoryStream(data));
        if (codec is null) return frames;

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var frameInfo = codec.FrameInfo;
        int count = Math.Max(1, codec.FrameCount);
        SKBitmap? prev = null; int prevIndex = -1;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var bmp = new SKBitmap(info);
                int required = i < frameInfo.Length ? frameInfo[i].RequiredFrame : -1;
                if (required >= 0 && required != prevIndex) required = -1;
                if (required >= 0) prev!.CopyTo(bmp);
                var result = codec.GetPixels(info, bmp.GetPixels(), new SKCodecOptions(i, required));
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { bmp.Dispose(); break; }
                prev?.Dispose();
                prev = bmp; prevIndex = i;

                using var image = SKImage.FromBitmap(bmp);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                int ms = i < frameInfo.Length && frameInfo[i].Duration > 0 ? frameInfo[i].Duration : fallbackDurationMs;
                frames.Add(new Frame(new Bitmap(new MemoryStream(png.ToArray())), ms));
            }
        }
        finally { prev?.Dispose(); }
        return frames;
    }

    /// <summary>
    /// Every frame as a SkiaSharp bitmap with its duration (for joining clips). The caller disposes them.
    /// <paramref name="maxFrames"/> stops early (0 = all).
    /// </summary>
    public static List<(SKBitmap Bitmap, int DurationMs)> DecodeRaw(byte[] data, int fallbackDurationMs = 62, int maxFrames = 0)
    {
        var frames = new List<(SKBitmap, int)>();
        using var codec = SKCodec.Create(new MemoryStream(data));
        if (codec is null) return frames;

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var frameInfo = codec.FrameInfo;
        int count = Math.Max(1, codec.FrameCount);
        if (maxFrames > 0) count = Math.Min(count, maxFrames);
        SKBitmap? prev = null; int prevIndex = -1;   // video frames build on the one before
        for (int i = 0; i < count; i++)
        {
            var bmp = new SKBitmap(info);
            int required = i < frameInfo.Length ? frameInfo[i].RequiredFrame : -1;
            if (required >= 0 && required != prevIndex) required = -1;   // not kept: decode on its own
            if (required >= 0) prev!.CopyTo(bmp);                        // this frame only paints what changed
            var result = codec.GetPixels(info, bmp.GetPixels(), new SKCodecOptions(i, required));
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { bmp.Dispose(); break; }
            prev = bmp; prevIndex = i;
            int ms = i < frameInfo.Length && frameInfo[i].Duration > 0 ? frameInfo[i].Duration : fallbackDurationMs;
            frames.Add((bmp, ms));
        }
        return frames;
    }

    /// <summary>The last frame of a clip as a PNG (where "Keep going" starts the next part), or null.</summary>
    public static byte[]? LastFramePng(byte[] data)
    {
        var frames = DecodeRaw(data);
        try
        {
            if (frames.Count == 0) return null;
            using var image = SKImage.FromBitmap(frames[^1].Bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
        finally { foreach (var f in frames) f.Bitmap.Dispose(); }
    }

    /// <summary>A clip's size and frame count from its header, or null when it can't be read.</summary>
    public static (int Width, int Height, int Frames)? Info(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            return codec is null ? null : (codec.Info.Width, codec.Info.Height, Math.Max(1, codec.FrameCount));
        }
        catch { return null; }
    }

    /// <summary>A small picture of a clip's first frame, for the album. Null when it can't be read.</summary>
    public static Bitmap? FirstFrameThumb(string path, int width)
    {
        try
        {
            var frames = DecodeRaw(File.ReadAllBytes(path), maxFrames: 1);
            if (frames.Count == 0) return null;
            using var bmp = frames[0].Bitmap;
            using var image = SKImage.FromBitmap(bmp);
            using var png = image.Encode(SKEncodedImageFormat.Png, 90);
            return Bitmap.DecodeToWidth(new MemoryStream(png.ToArray()), width);
        }
        catch { return null; }
    }

    /// <summary>
    /// Joins two clips into one: all of the first, then the second without its first frame (it
    /// repeats the first clip's last frame, which it started from). Both must be the same size.
    /// </summary>
    public static byte[] Join(byte[] first, byte[] second, int frameMs)
    {
        var a = DecodeRaw(first);
        var b = DecodeRaw(second);
        try
        {
            if (a.Count == 0 || b.Count == 0) throw new InvalidOperationException("One of the clips couldn't be read.");
            if (a[0].Bitmap.Width != b[0].Bitmap.Width || a[0].Bitmap.Height != b[0].Bitmap.Height)
                throw new InvalidOperationException("The clips are different sizes.");
            var all = new List<SKBitmap>(a.Count + b.Count);
            foreach (var f in a) all.Add(f.Bitmap);
            for (int i = 1; i < b.Count; i++) all.Add(b[i].Bitmap);
            return AnimatedWebpWriter.Write(all, frameMs);
        }
        finally
        {
            foreach (var f in a) f.Bitmap.Dispose();
            foreach (var f in b) f.Bitmap.Dispose();
        }
    }
}

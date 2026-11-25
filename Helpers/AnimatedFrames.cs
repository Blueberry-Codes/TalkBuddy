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
        var frames = new List<Frame>();
        using var codec = SKCodec.Create(new MemoryStream(data));
        if (codec is null) return frames;

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var frameInfo = codec.FrameInfo;
        int count = Math.Max(1, codec.FrameCount);
        SKBitmap? prev = null; int prevIndex = -1;   // only the last frame is kept: video frames build on it
        try
        {
            for (int i = 0; i < count; i++)
            {
                var bmp = new SKBitmap(info);
                int required = i < frameInfo.Length ? frameInfo[i].RequiredFrame : -1;
                if (required >= 0 && required != prevIndex) required = -1;   // not kept: decode on its own
                if (required >= 0) prev!.CopyTo(bmp);                        // this frame only paints what changed
                var options = new SKCodecOptions(i, required);
                var result = codec.GetPixels(info, bmp.GetPixels(), options);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { bmp.Dispose(); break; }
                prev?.Dispose();
                prev = bmp; prevIndex = i;

                using var image = SKImage.FromBitmap(bmp);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                int ms = i < frameInfo.Length && frameInfo[i].Duration > 0 ? frameInfo[i].Duration : fallbackDurationMs;
                frames.Add(new Frame(new Bitmap(new MemoryStream(png.ToArray())), ms));
            }
        }
        finally
        {
            prev?.Dispose();
        }
        return frames;
    }
}

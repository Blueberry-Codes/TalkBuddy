using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Media.Imaging;
using System.Text;
using SkiaSharp;

namespace TalkBuddy.Helpers;

/// <summary>
/// Turns a clip (the picture engine's animated WebP videos, a GIF, or an AVI with sound, see <see cref="AviClip"/>)
/// into frames that an Image control can play with a timer. Uses SkiaSharp, which Avalonia already ships, so playing
/// a clip needs no video library.
/// </summary>
public static class AnimatedFrames
{
    public sealed record Frame(Bitmap Picture, int DurationMs);

    /// <summary>
    /// Decodes every frame (each composed over the frames it builds on). Empty if unreadable. With
    /// <paramref name="maxWidth"/>, wider frames are decoded that wide (an enhanced clip's 3072 px frames would
    /// otherwise need 25 MB each).
    /// </summary>
    public static List<Frame> Decode(byte[] data, int fallbackDurationMs = 62, int maxWidth = 0)
    {
        if (AviClip.IsAvi(data))
        {
            var clip = AviClip.Read(data);
            int ms = (int)Math.Round(1000 / Math.Max(1, clip.Fps));
            bool shrink = maxWidth > 0 && clip.Width > maxWidth;
            var list = new List<Frame>(clip.Frames.Count);
            foreach (var jpeg in clip.Frames)
                try
                {
                    var picture = shrink ? Bitmap.DecodeToWidth(new MemoryStream(jpeg), maxWidth, BitmapInterpolationMode.HighQuality) : new Bitmap(new MemoryStream(jpeg));
                    list.Add(new Frame(picture, ms));
                }
                catch { break; }
            return list;
        }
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

                using var smaller = maxWidth > 0 && bmp.Width > maxWidth
                    ? bmp.Resize(new SKImageInfo(maxWidth, Math.Max(1, (int)Math.Round(bmp.Height * (double)maxWidth / bmp.Width)), SKColorType.Rgba8888, SKAlphaType.Premul),
                                 new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    : null;
                using var image = SKImage.FromBitmap(smaller ?? bmp);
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
        if (AviClip.IsAvi(data))
        {
            var clip = AviClip.Read(data);
            int ms = (int)Math.Round(1000 / Math.Max(1, clip.Fps));
            foreach (var jpeg in maxFrames > 0 ? clip.Frames.Take(maxFrames) : clip.Frames)
            {
                var bmp = SKBitmap.Decode(jpeg);
                if (bmp is null) break;
                frames.Add((bmp, ms));
            }
            return frames;
        }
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

    /// <summary>
    /// A clip's frames one at a time (for saving it as an MP4): only the current frame and the one it builds on are
    /// in memory. Each bitmap is disposed once the next is asked for, so use it before moving on.
    /// </summary>
    public static IEnumerable<SKBitmap> EachFrame(byte[] data)
    {
        if (AviClip.IsAvi(data))
        {
            foreach (var jpeg in AviClip.Read(data).Frames)
            {
                using var bmp = SKBitmap.Decode(jpeg);
                if (bmp is not null) yield return bmp;
            }
            yield break;
        }
        using var codec = SKCodec.Create(new MemoryStream(data));
        if (codec is null) yield break;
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
                yield return bmp;
            }
        }
        finally { prev?.Dispose(); }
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
        if (Path.GetExtension(path).Equals(".avi", StringComparison.OrdinalIgnoreCase)) return AviClip.ReadInfo(path);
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
            // Only the first frame is read from the file (a long clip is tens of megabytes, and the album shows several)
            if (FirstFrameBytes(path) is { } first)
                try { return Bitmap.DecodeToWidth(new MemoryStream(first), width); } catch { }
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
    /// A clip's first frame, reading only the parts of the file it needs: an AVI's first picture (a JPEG), or an
    /// animated WebP cut down to its first frame (a one-frame WebP of its own). Null for anything else, or a file laid
    /// out differently; the caller then reads the whole file.
    /// </summary>
    internal static byte[]? FirstFrameBytes(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
            var head = new byte[12];
            file.ReadExactly(head);
            if (Encoding.ASCII.GetString(head, 0, 4) != "RIFF") return null;
            long end = Math.Min(file.Length, 8 + (long)BitConverter.ToUInt32(head, 4));
            return Encoding.ASCII.GetString(head, 8, 4) switch
            {
                "AVI " => FirstAviFrame(file, end),
                "WEBP" => FirstWebpFrame(file, end),
                _ => null,
            };
        }
        catch { return null; }
    }

    private static bool NextChunk(Stream s, long end, out string id, out long size)
    {
        id = ""; size = 0;
        if (s.Position + 8 > end) return false;
        var h = new byte[8];
        s.ReadExactly(h);
        id = Encoding.ASCII.GetString(h, 0, 4);
        size = BitConverter.ToUInt32(h, 4);
        return true;
    }

    private static byte[]? FirstAviFrame(Stream s, long end)
    {
        // The same stream numbering as AviClip.Read: the video's chunks are "00dc" when it's the first stream
        string videoId = "00dc";
        int streams = 0;
        byte[]? found = null;

        bool Walk(long stop, bool inMovi)
        {
            while (NextChunk(s, stop, out var id, out var size))
            {
                long body = s.Position, next = Math.Min(stop, body + size + (size & 1));
                if (id is "LIST" or "RIFF")
                {
                    if (size < 4) return false;
                    var kind = new byte[4];
                    s.ReadExactly(kind);
                    if (Walk(Math.Min(stop, body + size), inMovi || Encoding.ASCII.GetString(kind) == "movi")) return true;
                }
                else if (id == "strh" && size >= 4)
                {
                    var type = new byte[4];
                    s.ReadExactly(type);
                    if (Encoding.ASCII.GetString(type) == "vids") videoId = streams.ToString("00") + "dc";
                    streams++;
                }
                else if (inMovi && id == videoId && size > 0)   // an empty one is a dropped frame
                {
                    if (size > 64_000_000) return true;          // not a picture: give up (found stays null)
                    found = new byte[size];
                    s.ReadExactly(found);
                    return true;
                }
                s.Position = next;
            }
            return false;
        }

        Walk(end, false);
        return found;
    }

    private static byte[]? FirstWebpFrame(Stream s, long end)
    {
        // An animated WebP is VP8X, (ICCP), ANIM, then one ANMF chunk per frame: keep everything up to the first ANMF
        using var kept = new MemoryStream();
        while (NextChunk(s, end, out var id, out var size))
        {
            if (id is "VP8 " or "VP8L") return null;   // a still picture: it's small, read it the usual way
            if (size > 64_000_000) return null;
            long padded = size + (size & 1);
            if (id is "VP8X" or "ICCP" or "ANIM" or "ANMF")
            {
                var body = new byte[padded];
                s.ReadExactly(body, 0, (int)Math.Min(padded, end - s.Position));
                if (id == "VP8X" && size >= 1) body[0] &= 0xF3;   // no EXIF or XMP chunks come along
                kept.Write(Encoding.ASCII.GetBytes(id));
                kept.Write(BitConverter.GetBytes((uint)size));
                kept.Write(body);
                if (id == "ANMF")
                {
                    var one = new MemoryStream();
                    one.Write("RIFF"u8);
                    one.Write(BitConverter.GetBytes((uint)(4 + kept.Length)));
                    one.Write("WEBP"u8);
                    kept.WriteTo(one);
                    return one.ToArray();
                }
            }
            else s.Position = Math.Min(end, s.Position + padded);
        }
        return null;
    }

    /// <summary>
    /// Joins two clips into one: all of the first, then the second without its first frame (it
    /// repeats the first clip's last frame, which it started from). Both must be the same size.
    /// </summary>
    public static byte[] Join(byte[] first, byte[] second, int frameMs)
    {
        // Either part has sound: the joined clip is an AVI with both parts' sound (silence for a silent part)
        if (AviClip.IsAvi(first) || AviClip.IsAvi(second))
            return AviClip.Join(AsAvi(first, frameMs), AsAvi(second, frameMs)).Write();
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

    /// <summary>A clip as an <see cref="AviClip"/>: an AVI as it is, an animated WebP with its frames as JPEGs and no sound.</summary>
    public static AviClip AsAvi(byte[] data, int frameMs)
    {
        if (AviClip.IsAvi(data)) return AviClip.Read(data);
        var frames = DecodeRaw(data, frameMs);
        try
        {
            if (frames.Count == 0) throw new InvalidOperationException("One of the clips couldn't be read.");
            var jpegs = new List<byte[]>(frames.Count);
            foreach (var (bitmap, _) in frames)
            {
                using var image = SKImage.FromBitmap(bitmap);
                using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 92);
                jpegs.Add(jpeg.ToArray());
            }
            return new AviClip { Width = frames[0].Bitmap.Width, Height = frames[0].Bitmap.Height, Fps = 1000.0 / Math.Max(1, frameMs), Frames = jpegs };
        }
        finally { foreach (var f in frames) f.Bitmap.Dispose(); }
    }
}

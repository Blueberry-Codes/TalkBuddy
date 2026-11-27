using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SkiaSharp;

namespace TalkBuddy.Helpers;

/// <summary>
/// Writes an animated WebP from frames. SkiaSharp (already in TalkBuddy through Avalonia) can read
/// animated WebP but only write still pictures, so each frame is encoded as a still WebP and the
/// frames are wrapped in the WebP animation container (RIFF: VP8X, ANIM, then one ANMF per frame),
/// following Google's WebP container specification. Used to join video takes ("Keep going").
/// </summary>
public static class AnimatedWebpWriter
{
    /// <summary>
    /// Encodes the frames (all the same size) as an animated WebP that loops forever.
    /// <paramref name="frameMs"/> is how long each frame shows; quality is 0 to 100 (lossy).
    /// </summary>
    public static byte[] Write(IReadOnlyList<SKBitmap> frames, int frameMs, int quality = 90)
    {
        if (frames.Count == 0) throw new ArgumentException("No frames to write.", nameof(frames));
        int width = frames[0].Width, height = frames[0].Height;
        if (width < 1 || height < 1 || width > 16384 || height > 16384) throw new ArgumentException("Frame size out of range.");
        frameMs = Math.Clamp(frameMs, 1, 0xFFFFFF);

        using var body = new MemoryStream();
        // VP8X: the extended header saying "this file is animated", with the canvas size
        WriteChunk(body, "VP8X", w =>
        {
            w.Write((byte)0x02);              // flags: animation
            w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);
            Write24(w, width - 1);
            Write24(w, height - 1);
        });
        // ANIM: background colour (unused, we never blend) and loop forever
        WriteChunk(body, "ANIM", w => { w.Write(0u); w.Write((ushort)0); });

        foreach (var frame in frames)
        {
            if (frame.Width != width || frame.Height != height) throw new ArgumentException("Every frame must be the same size.");
            var still = EncodeStill(frame, quality);
            var imageChunks = ImageChunks(still);
            WriteChunk(body, "ANMF", w =>
            {
                Write24(w, 0); Write24(w, 0);          // offset (in units of 2 pixels)
                Write24(w, width - 1); Write24(w, height - 1);
                Write24(w, frameMs);
                w.Write((byte)0x02);                   // don't blend with the previous frame; no disposal
                w.Write(imageChunks);
            });
        }

        using var file = new MemoryStream();
        using (var w = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write((uint)(4 + body.Length));
            w.Write(Encoding.ASCII.GetBytes("WEBP"));
            body.Position = 0;
            body.CopyTo(file);
        }
        return file.ToArray();
    }

    private static byte[] EncodeStill(SKBitmap frame, int quality)
    {
        using var image = SKImage.FromBitmap(frame);
        using var data = image.Encode(SKEncodedImageFormat.Webp, Math.Clamp(quality, 0, 100))
            ?? throw new InvalidOperationException("Couldn't encode a frame.");
        return data.ToArray();
    }

    // The image data of a still WebP: its ALPH and VP8/VP8L chunks, exactly as stored (with padding)
    private static byte[] ImageChunks(byte[] still)
    {
        if (still.Length < 12 || Encoding.ASCII.GetString(still, 0, 4) != "RIFF" || Encoding.ASCII.GetString(still, 8, 4) != "WEBP")
            throw new InvalidOperationException("The frame isn't a WebP picture.");
        using var outp = new MemoryStream();
        int pos = 12;
        bool found = false;
        while (pos + 8 <= still.Length)
        {
            var fourcc = Encoding.ASCII.GetString(still, pos, 4);
            int size = BitConverter.ToInt32(still, pos + 4);
            int total = 8 + size + (size & 1);
            if (size < 0 || pos + 8 + size > still.Length) break;
            if (fourcc is "ALPH" or "VP8 " or "VP8L")
            {
                outp.Write(still, pos, Math.Min(total, still.Length - pos));
                if ((size & 1) == 1 && pos + total > still.Length) outp.WriteByte(0);
                if (fourcc != "ALPH") found = true;
            }
            pos += total;
        }
        if (!found) throw new InvalidOperationException("The frame has no picture data.");
        return outp.ToArray();
    }

    private static void WriteChunk(Stream s, string fourcc, Action<BinaryWriter> payload)
    {
        using var data = new MemoryStream();
        using (var w = new BinaryWriter(data, Encoding.ASCII, leaveOpen: true)) payload(w);
        using var bw = new BinaryWriter(s, Encoding.ASCII, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes(fourcc));
        bw.Write((uint)data.Length);
        bw.Write(data.GetBuffer(), 0, (int)data.Length);
        if ((data.Length & 1) == 1) bw.Write((byte)0);
    }

    private static void Write24(BinaryWriter w, int value)
    {
        w.Write((byte)(value & 0xFF));
        w.Write((byte)((value >> 8) & 0xFF));
        w.Write((byte)((value >> 16) & 0xFF));
    }
}

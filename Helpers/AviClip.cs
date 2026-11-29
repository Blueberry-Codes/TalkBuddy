using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TalkBuddy.Helpers;

/// <summary>
/// A video clip with sound, as the picture engine makes it for LTX: an AVI of JPEG frames (MJPEG) and plain 16-bit
/// sound (PCM, 48 kHz stereo). One file holds picture and sound, and plays with sound in Windows' own players, so
/// TalkBuddy keeps it as it is; this reads it (frames, sound), joins two of them ("Keep going") and writes one back,
/// all without a video library. Silent clips stay animated WebP.
/// </summary>
public sealed class AviClip
{
    public int Width { get; init; }
    public int Height { get; init; }
    public double Fps { get; init; } = 24;
    /// <summary>Each frame as a JPEG file's bytes.</summary>
    public List<byte[]> Frames { get; init; } = [];
    /// <summary>The sound: 16-bit PCM, <see cref="Channels"/> interleaved; empty for none.</summary>
    public byte[] Sound { get; init; } = [];
    public int SampleRate { get; init; } = 48000;
    public int Channels { get; init; } = 2;

    public bool HasSound => Sound.Length > 0;
    /// <summary>Bytes of sound per second (and per sample, all channels: <see cref="Channels"/> × 2).</summary>
    public int BytesPerSecond => SampleRate * Channels * 2;

    /// <summary>True for an AVI file's first bytes ("RIFF....AVI ").</summary>
    public static bool IsAvi(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("AVI "u8);

    // ── Reading ──────────────────────────────────────────────────────────────

    /// <summary>Reads a clip. Throws InvalidDataException when it isn't an MJPEG AVI TalkBuddy can read.</summary>
    public static AviClip Read(byte[] data)
    {
        if (!IsAvi(data)) throw new InvalidDataException("It isn't an AVI clip.");
        int width = 0, height = 0, rate = 48000, channels = 2;
        double fps = 24;
        string videoId = "00dc", soundId = "01wb";
        int streamIndex = 0;
        string? currentType = null;
        var frames = new List<byte[]>();
        var sound = new MemoryStream();

        void Walk(int off, int end, bool inMovi)
        {
            while (off + 8 <= end)
            {
                var id = Encoding.ASCII.GetString(data, off, 4);
                int size = BitConverter.ToInt32(data, off + 4);
                int body = off + 8;
                if (size < 0 || body + size > data.Length) size = Math.Max(0, data.Length - body);
                if (id is "RIFF" or "LIST")
                {
                    if (body + 4 > data.Length) throw new InvalidDataException("The clip file is cut short.");
                    var kind = Encoding.ASCII.GetString(data, body, 4);
                    Walk(body + 4, body + size, inMovi || kind == "movi");
                }
                else if (id == "avih" && size >= 40)
                {
                    int microseconds = BitConverter.ToInt32(data, body);
                    if (microseconds > 0) fps = 1_000_000.0 / microseconds;
                    width = BitConverter.ToInt32(data, body + 32);
                    height = BitConverter.ToInt32(data, body + 36);
                }
                else if (id == "strh" && size >= 28)
                {
                    currentType = Encoding.ASCII.GetString(data, body, 4);
                    int scale = BitConverter.ToInt32(data, body + 20), r = BitConverter.ToInt32(data, body + 24);
                    var prefix = streamIndex.ToString("00");
                    if (currentType == "vids") { videoId = prefix + "dc"; if (scale > 0 && r > 0) fps = r / (double)scale; }
                    else if (currentType == "auds") soundId = prefix + "wb";
                    streamIndex++;
                }
                else if (id == "strf" && currentType == "auds" && size >= 16)
                {
                    channels = BitConverter.ToInt16(data, body + 2);
                    rate = BitConverter.ToInt32(data, body + 4);
                    if (BitConverter.ToInt16(data, body) != 1 || BitConverter.ToInt16(data, body + 14) != 16)
                        throw new InvalidDataException("The clip's sound isn't plain 16-bit sound.");
                }
                else if (inMovi && id == videoId && size > 0) frames.Add(data.AsSpan(body, size).ToArray());   // an empty one is a dropped frame
                else if (inMovi && id == soundId) sound.Write(data, body, size);
                off = body + size + (size & 1);
            }
        }
        Walk(0, data.Length, false);
        if (frames.Count == 0) throw new InvalidDataException("The clip has no frames TalkBuddy can read.");
        return new AviClip
        {
            Width = width, Height = height, Fps = fps, Frames = frames, Sound = sound.ToArray(),
            SampleRate = rate, Channels = Math.Max(1, channels),
        };
    }

    /// <summary>Size and frame count from the file's header (for the album), or null.</summary>
    public static (int Width, int Height, int Frames)? ReadInfo(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var head = new byte[Math.Min(4096, (int)file.Length)];
            file.ReadExactly(head);
            if (!IsAvi(head)) return null;
            int at = IndexOf(head, "avih"u8);
            if (at < 0 || at + 48 > head.Length) return null;
            int body = at + 8;
            return (BitConverter.ToInt32(head, body + 32), BitConverter.ToInt32(head, body + 36), BitConverter.ToInt32(head, body + 16));
        }
        catch { return null; }
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> what) => data.AsSpan().IndexOf(what);

    /// <summary>An AVI file's frame rate from its header, or null (not an AVI, or unreadable).</summary>
    public static double? ReadFps(string path)
    {
        try
        {
            if (!path.EndsWith(".avi", StringComparison.OrdinalIgnoreCase)) return null;
            using var file = File.OpenRead(path);
            var head = new byte[Math.Min(4096, (int)file.Length)];
            file.ReadExactly(head);
            int at = IndexOf(head, "avih"u8);
            if (!IsAvi(head) || at < 0 || at + 12 > head.Length) return null;
            int microseconds = BitConverter.ToInt32(head, at + 8);
            return microseconds > 0 ? 1_000_000.0 / microseconds : null;
        }
        catch { return null; }
    }

    // ── Joining ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The second clip after the first, without its first frame (it repeats the first clip's last frame, which it
    /// started from) and that frame's share of its sound. A silent part gets silence, so the sound stays in step.
    /// </summary>
    public static AviClip Join(AviClip first, AviClip second)
    {
        if (first.Width != second.Width || first.Height != second.Height) throw new InvalidOperationException("The clips are different sizes.");
        int rate = first.HasSound ? first.SampleRate : second.SampleRate;
        int channels = first.HasSound ? first.Channels : second.Channels;
        int block = channels * 2;
        // The part with sound says the frame rate (a silent WebP part only knows its frames' rounded length)
        double fps = first.HasSound ? first.Fps : second.HasSound ? second.Fps : first.Fps > 0 ? first.Fps : second.Fps;

        byte[] SoundFor(AviClip clip, int skipFrames)
        {
            // The sound for this part's frames: its own, cut or padded with silence to exactly as long as its frames
            // last, so each join starts the next part's sound on its first frame
            long wanted = Math.Max(0, (long)Math.Round((clip.Frames.Count - skipFrames) / fps * rate) * block);
            var part = new byte[wanted];
            if (!clip.HasSound || clip.SampleRate != rate || clip.Channels != channels) return part;
            long skip = (long)Math.Round(skipFrames / fps * rate) * block;
            skip = Math.Min(skip, clip.Sound.Length - clip.Sound.Length % block);
            var own = clip.Sound.AsSpan((int)skip);
            own[..(int)Math.Min(own.Length, wanted)].CopyTo(part);
            return part;
        }

        bool anySound = first.HasSound || second.HasSound;
        var frames = new List<byte[]>(first.Frames.Count + second.Frames.Count);
        frames.AddRange(first.Frames);
        frames.AddRange(second.Frames.Skip(1));
        return new AviClip
        {
            Width = first.Width, Height = first.Height, Fps = fps, Frames = frames,
            Sound = anySound ? [.. SoundFor(first, 0), .. SoundFor(second, 1)] : [],
            SampleRate = rate, Channels = channels,
        };
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    /// <summary>The clip as an AVI file (MJPEG frames, then the sound in one piece, with an index).</summary>
    public byte[] Write()
    {
        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms, Encoding.ASCII);
        int streams = HasSound ? 2 : 1;
        int maxFrame = Frames.Count == 0 ? 0 : Frames.Max(f => f.Length);

        long Begin(string id, string? kind = null)
        {
            w.Write(Encoding.ASCII.GetBytes(id));
            long at = ms.Position;
            w.Write(0);
            if (kind is not null) w.Write(Encoding.ASCII.GetBytes(kind));
            return at;
        }
        void End(long at)
        {
            long end = ms.Position;
            ms.Position = at;
            w.Write((int)(end - at - 4));
            ms.Position = end;
            if ((end - at) % 2 == 1) w.Write((byte)0);
        }
        void Chunk(string id, byte[] body)
        {
            w.Write(Encoding.ASCII.GetBytes(id));
            w.Write(body.Length);
            w.Write(body);
            if (body.Length % 2 == 1) w.Write((byte)0);
        }

        long riff = Begin("RIFF", "AVI ");
        long hdrl = Begin("LIST", "hdrl");
        long avih = Begin("avih");
        w.Write((int)Math.Round(1_000_000 / Fps));   // microseconds per frame
        w.Write((int)(maxFrame * Fps + (HasSound ? BytesPerSecond : 0)));
        w.Write(0);                                   // padding granularity
        w.Write(0x10);                                // AVIF_HASINDEX
        w.Write(Frames.Count);
        w.Write(0);
        w.Write(streams);
        w.Write(maxFrame);
        w.Write(Width); w.Write(Height);
        w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        End(avih);

        // The frames: Fps as a fraction (24/1, or 1000ths for anything else)
        (int rate, int scale) = Math.Abs(Fps - Math.Round(Fps)) < 1e-6 ? ((int)Math.Round(Fps), 1) : ((int)Math.Round(Fps * 1000), 1000);
        long strl = Begin("LIST", "strl");
        long strh = Begin("strh");
        w.Write("vids"u8.ToArray()); w.Write("MJPG"u8.ToArray());
        w.Write(0); w.Write((short)0); w.Write((short)0); w.Write(0);
        w.Write(scale); w.Write(rate); w.Write(0); w.Write(Frames.Count);
        w.Write(maxFrame); w.Write(-1); w.Write(0);
        w.Write((short)0); w.Write((short)0); w.Write((short)Width); w.Write((short)Height);
        End(strh);
        long strf = Begin("strf");
        w.Write(40); w.Write(Width); w.Write(Height); w.Write((short)1); w.Write((short)24);
        w.Write("MJPG"u8.ToArray()); w.Write(Width * Height * 3); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        End(strf);
        End(strl);

        if (HasSound)
        {
            int block = Channels * 2;
            long astrl = Begin("LIST", "strl");
            long astrh = Begin("strh");
            w.Write("auds"u8.ToArray()); w.Write(0);
            w.Write(0); w.Write((short)0); w.Write((short)0); w.Write(0);
            w.Write(block); w.Write(BytesPerSecond); w.Write(0); w.Write(Sound.Length / block);
            w.Write(BytesPerSecond); w.Write(-1); w.Write(block);
            w.Write((short)0); w.Write((short)0); w.Write((short)0); w.Write((short)0);
            End(astrh);
            long astrf = Begin("strf");
            w.Write((short)1); w.Write((short)Channels); w.Write(SampleRate); w.Write(BytesPerSecond);
            w.Write((short)block); w.Write((short)16);
            End(astrf);
            End(astrl);
        }
        End(hdrl);

        long movi = Begin("LIST", "movi");
        long moviData = ms.Position - 4;   // index offsets count from the "movi" word
        var index = new List<(string Id, int Offset, int Size)>();
        foreach (var frame in Frames)
        {
            index.Add(("00dc", (int)(ms.Position - moviData), frame.Length));
            Chunk("00dc", frame);
        }
        if (HasSound)
        {
            index.Add(("01wb", (int)(ms.Position - moviData), Sound.Length));
            Chunk("01wb", Sound);
        }
        End(movi);

        long idx1 = Begin("idx1");
        foreach (var (id, offset, size) in index)
        {
            w.Write(Encoding.ASCII.GetBytes(id));
            w.Write(id.EndsWith("dc", StringComparison.Ordinal) ? 0x10 : 0);   // every JPEG frame stands alone (a keyframe)
            w.Write(offset);
            w.Write(size);
        }
        End(idx1);
        End(riff);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>The sound as a WAV file (for playing it).</summary>
    public byte[] SoundAsWav()
    {
        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + Sound.Length); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)Channels); w.Write(SampleRate);
        w.Write(BytesPerSecond); w.Write((short)(Channels * 2)); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(Sound.Length); w.Write(Sound);
        w.Flush();
        return ms.ToArray();
    }
}

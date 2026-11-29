using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SkiaSharp;

namespace TalkBuddy.Helpers;

/// <summary>
/// Writes an MP4 (H.264 video, AAC sound) with Windows' own Media Foundation: the format phones, chat apps and
/// websites expect, made offline with what Windows already has (no ffmpeg, nothing to download). Frames come one at
/// a time, so a long clip never sits in memory whole. Windows N editions have no Media Foundation unless the Media
/// Feature Pack is installed; <see cref="Mp4Exception"/> says so.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe class Mp4Writer
{
    public sealed class Mp4Exception(string message, Exception? inner = null) : Exception(message, inner);

    /// <summary>Sound for the MP4: 16-bit PCM, interleaved.</summary>
    public sealed record Sound(byte[] Pcm, int SampleRate, int Channels);

    /// <summary>
    /// Writes <paramref name="frames"/> (any size; each is fitted to width x height) at <paramref name="fps"/>, with
    /// <paramref name="sound"/> when given, to <paramref name="path"/>. Written beside it first and moved into place
    /// when complete, so a failed or stopped export leaves nothing half-made.
    /// </summary>
    public static void Write(string path, int width, int height, double fps, IEnumerable<SKBitmap> frames, Sound? sound,
        Action<int>? framesDone = null, CancellationToken ct = default)
    {
        if (width < 16 || height < 16) throw new Mp4Exception("The clip is too small for an MP4.");
        width &= ~1; height &= ~1;   // H.264 needs even sides
        fps = Math.Clamp(fps, 1, 120);
        // AAC takes 44.1 or 48 kHz, mono or stereo; anything else is left out rather than failing the video
        if (sound is not null && (sound.SampleRate is not (44100 or 48000) || sound.Channels is not (1 or 2) || sound.Pcm.Length == 0)) sound = null;

        var partial = path + ".making.mp4";   // Media Foundation picks the container from the name
        try
        {
            int hr;
            try { hr = MFStartup(MfVersion, 0); }
            catch (DllNotFoundException ex) { throw new Mp4Exception(NoMediaFoundation, ex); }
            if (hr < 0) throw new Mp4Exception(NoMediaFoundation);
            try { WriteFile(partial, width, height, fps, frames, sound, framesDone, ct); }
            finally { MFShutdown(); }
            File.Move(partial, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(partial); } catch { }
            throw;
        }
    }

    private const string NoMediaFoundation =
        "Windows' video maker (Media Foundation) isn't on this PC. Windows N editions get it with Microsoft's free Media Feature Pack.";

    private static void WriteFile(string path, int width, int height, double fps, IEnumerable<SKBitmap> frames, Sound? sound,
        Action<int>? framesDone, CancellationToken ct)
    {
        IntPtr attributes = 0, writer = 0, videoOut = 0, videoIn = 0, audioOut = 0, audioIn = 0;
        try
        {
            Check(MFCreateAttributes(out attributes, 2), "start");
            SetUInt32(attributes, MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);   // the graphics card's encoder when it has one
            SetGuid(attributes, MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_MPEG4);
            Check(MFCreateSinkWriterFromURL(path, 0, attributes, out writer), "create the file");

            // The video: H.264 Main profile, a bitrate that suits the size
            long bitrate = Math.Clamp((long)(width * (long)height * fps * 0.3), 1_000_000, 20_000_000);
            (uint num, uint den) rate = Math.Abs(fps - Math.Round(fps)) < 0.001 ? ((uint)Math.Round(fps), 1u) : ((uint)Math.Round(fps * 1000), 1000u);
            Check(MFCreateMediaType(out videoOut), "describe the video");
            SetGuid(videoOut, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(videoOut, MF_MT_SUBTYPE, MFVideoFormat_H264);
            SetUInt32(videoOut, MF_MT_AVG_BITRATE, (uint)bitrate);
            SetUInt32(videoOut, MF_MT_INTERLACE_MODE, 2);   // progressive
            SetUInt32(videoOut, MF_MT_MPEG2_PROFILE, 77);   // Main: plays everywhere
            SetUInt64(videoOut, MF_MT_FRAME_SIZE, Pack((uint)width, (uint)height));
            SetUInt64(videoOut, MF_MT_FRAME_RATE, Pack(rate.num, rate.den));
            SetUInt64(videoOut, MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
            uint videoStream;
            Check(AddStream(writer, videoOut, &videoStream), "add the video");

            Check(MFCreateMediaType(out videoIn), "describe the frames");
            SetGuid(videoIn, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(videoIn, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
            SetUInt32(videoIn, MF_MT_INTERLACE_MODE, 2);
            SetUInt64(videoIn, MF_MT_FRAME_SIZE, Pack((uint)width, (uint)height));
            SetUInt64(videoIn, MF_MT_FRAME_RATE, Pack(rate.num, rate.den));
            SetUInt64(videoIn, MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
            SetUInt32(videoIn, MF_MT_DEFAULT_STRIDE, (uint)(width * 4));   // rows top to bottom
            Check(SetInputMediaType(writer, videoStream, videoIn, 0), "accept the frames");

            uint audioStream = 0;
            int block = 0;
            if (sound is not null)
            {
                block = sound.Channels * 2;
                Check(MFCreateMediaType(out audioOut), "describe the sound");
                SetGuid(audioOut, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                SetGuid(audioOut, MF_MT_SUBTYPE, MFAudioFormat_AAC);
                SetUInt32(audioOut, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                SetUInt32(audioOut, MF_MT_AUDIO_SAMPLES_PER_SECOND, (uint)sound.SampleRate);
                SetUInt32(audioOut, MF_MT_AUDIO_NUM_CHANNELS, (uint)sound.Channels);
                SetUInt32(audioOut, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000);   // 192 kbit/s
                Check(AddStream(writer, audioOut, &audioStream), "add the sound");

                Check(MFCreateMediaType(out audioIn), "describe the sound's samples");
                SetGuid(audioIn, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                SetGuid(audioIn, MF_MT_SUBTYPE, MFAudioFormat_PCM);
                SetUInt32(audioIn, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                SetUInt32(audioIn, MF_MT_AUDIO_SAMPLES_PER_SECOND, (uint)sound.SampleRate);
                SetUInt32(audioIn, MF_MT_AUDIO_NUM_CHANNELS, (uint)sound.Channels);
                SetUInt32(audioIn, MF_MT_AUDIO_BLOCK_ALIGNMENT, (uint)block);
                SetUInt32(audioIn, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (uint)(block * sound.SampleRate));
                Check(SetInputMediaType(writer, audioStream, audioIn, 0), "accept the sound");
            }

            Check(BeginWriting(writer), "begin");

            long frameTicks = (long)Math.Round(10_000_000 / fps);
            int stride = width * 4;
            int soundAt = 0;                         // bytes of sound written so far
            int chunk = sound is null ? 0 : 1024 * block;   // about 21 ms a piece
            using var canvasBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(canvasBitmap);
            using var paint = new SKPaint { IsAntialias = true };
            int index = 0;
            foreach (var frame in frames)
            {
                ct.ThrowIfCancellationRequested();
                long time = index * frameTicks;
                // Sound up to the end of this frame goes first, so the two stay interleaved in the file
                if (sound is not null)
                {
                    long soundUntil = (long)((time + frameTicks) / 10_000_000.0 * sound.SampleRate) * block;
                    while (soundAt < sound.Pcm.Length && soundAt < soundUntil)
                    {
                        int length = Math.Min(chunk, sound.Pcm.Length - soundAt);
                        length -= length % block;
                        if (length <= 0) break;
                        long soundTime = (long)(soundAt / (double)block / sound.SampleRate * 10_000_000);
                        long soundTicks = (long)(length / (double)block / sound.SampleRate * 10_000_000);
                        WriteBytes(writer, audioStream, sound.Pcm.AsSpan(soundAt, length), soundTime, soundTicks);
                        soundAt += length;
                    }
                }

                canvas.Clear(SKColors.Black);
                if (frame.Width == width && frame.Height == height) canvas.DrawBitmap(frame, 0, 0);
                else canvas.DrawBitmap(frame, Fit(frame.Width, frame.Height, width, height));
                canvas.Flush();
                var pixels = canvasBitmap.GetPixelSpan();
                if (canvasBitmap.RowBytes == stride) WriteBytes(writer, videoStream, pixels[..(stride * height)], time, frameTicks);
                else
                {
                    var rows = new byte[stride * height];
                    for (int y = 0; y < height; y++) pixels.Slice(y * canvasBitmap.RowBytes, stride).CopyTo(rows.AsSpan(y * stride));
                    WriteBytes(writer, videoStream, rows, time, frameTicks);
                }
                index++;
                framesDone?.Invoke(index);
            }
            if (index == 0) throw new Mp4Exception("The clip has no frames to save.");
            // Any sound left past the last frame
            while (sound is not null && soundAt < sound.Pcm.Length)
            {
                int length = Math.Min(chunk, sound.Pcm.Length - soundAt);
                length -= length % block;
                if (length <= 0) break;
                long soundTime = (long)(soundAt / (double)block / sound.SampleRate * 10_000_000);
                WriteBytes(writer, audioStream, sound.Pcm.AsSpan(soundAt, length), soundTime, (long)(length / (double)block / sound.SampleRate * 10_000_000));
                soundAt += length;
            }
            Check(FinalizeWriting(writer), "finish the file");
        }
        finally
        {
            Release(audioIn); Release(audioOut); Release(videoIn); Release(videoOut); Release(writer); Release(attributes);
        }
    }

    /// <summary>Where a frame of another size goes: fitted inside, centred (black around it).</summary>
    private static SKRect Fit(int w, int h, int width, int height)
    {
        float scale = Math.Min(width / (float)w, height / (float)h);
        float dw = w * scale, dh = h * scale;
        return SKRect.Create((width - dw) / 2, (height - dh) / 2, dw, dh);
    }

    private static void WriteBytes(IntPtr writer, uint stream, ReadOnlySpan<byte> bytes, long time, long duration)
    {
        IntPtr buffer = 0, sample = 0;
        try
        {
            Check(MFCreateMemoryBuffer((uint)bytes.Length, out buffer), "make room for a piece");
            byte* data; uint max, current;
            Check(Lock(buffer, &data, &max, &current), "fill a piece");
            try { bytes.CopyTo(new Span<byte>(data, bytes.Length)); }
            finally { Unlock(buffer); }
            Check(SetCurrentLength(buffer, (uint)bytes.Length), "fill a piece");
            Check(MFCreateSample(out sample), "make a piece");
            Check(AddBuffer(sample, buffer), "make a piece");
            Check(SetSampleTime(sample, time), "time a piece");
            Check(SetSampleDuration(sample, duration), "time a piece");
            Check(WriteSample(writer, stream, sample), "write a piece");
        }
        finally { Release(sample); Release(buffer); }
    }

    private static ulong Pack(uint high, uint low) => ((ulong)high << 32) | low;

    private static void Check(int hr, string what)
    {
        if (hr >= 0) return;
        string why = unchecked((uint)hr) switch
        {
            0xC00D36B4 => "Windows' encoder didn't accept the clip's size or format",   // MF_E_INVALIDMEDIATYPE
            0xC00D5212 => "Windows has no MP4 encoder here",                           // MF_E_TOPO_CODEC_NOT_FOUND
            0x80070005 => "Windows refused to write there",                             // E_ACCESSDENIED
            0x80070020 => "another program is using that file",                        // sharing violation
            0x80070070 => "the disk is full",
            _ => $"Windows said 0x{hr:X8}",
        };
        throw new Mp4Exception($"Couldn't {what}: {why}.");
    }

    // ── Media Foundation, by hand (only the calls used here) ────────────────
    // Slots are positions in each interface's table of functions (IUnknown's three come first).

    private static IntPtr Slot(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    private static void Release(IntPtr obj)
    {
        if (obj != 0) ((delegate* unmanaged<IntPtr, uint>)Slot(obj, 2))(obj);
    }

    // IMFAttributes (also IMFMediaType): SetUINT32 21, SetUINT64 22, SetGUID 24
    private static void SetUInt32(IntPtr attributes, Guid key, uint value) =>
        Check(((delegate* unmanaged<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value), "describe the file");
    private static void SetUInt64(IntPtr attributes, Guid key, ulong value) =>
        Check(((delegate* unmanaged<IntPtr, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, value), "describe the file");
    private static void SetGuid(IntPtr attributes, Guid key, Guid value) =>
        Check(((delegate* unmanaged<IntPtr, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value), "describe the file");

    // IMFSinkWriter: AddStream 3, SetInputMediaType 4, BeginWriting 5, WriteSample 6, Finalize 11
    private static int AddStream(IntPtr writer, IntPtr type, uint* index) =>
        ((delegate* unmanaged<IntPtr, IntPtr, uint*, int>)Slot(writer, 3))(writer, type, index);
    private static int SetInputMediaType(IntPtr writer, uint stream, IntPtr type, IntPtr parameters) =>
        ((delegate* unmanaged<IntPtr, uint, IntPtr, IntPtr, int>)Slot(writer, 4))(writer, stream, type, parameters);
    private static int BeginWriting(IntPtr writer) => ((delegate* unmanaged<IntPtr, int>)Slot(writer, 5))(writer);
    private static int WriteSample(IntPtr writer, uint stream, IntPtr sample) =>
        ((delegate* unmanaged<IntPtr, uint, IntPtr, int>)Slot(writer, 6))(writer, stream, sample);
    private static int FinalizeWriting(IntPtr writer) => ((delegate* unmanaged<IntPtr, int>)Slot(writer, 11))(writer);

    // IMFSample: SetSampleTime 36, SetSampleDuration 38, AddBuffer 42 (after IMFAttributes' 30)
    private static int SetSampleTime(IntPtr sample, long time) => ((delegate* unmanaged<IntPtr, long, int>)Slot(sample, 36))(sample, time);
    private static int SetSampleDuration(IntPtr sample, long duration) => ((delegate* unmanaged<IntPtr, long, int>)Slot(sample, 38))(sample, duration);
    private static int AddBuffer(IntPtr sample, IntPtr buffer) => ((delegate* unmanaged<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer);

    // IMFMediaBuffer: Lock 3, Unlock 4, SetCurrentLength 6
    private static int Lock(IntPtr buffer, byte** data, uint* max, uint* current) =>
        ((delegate* unmanaged<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, data, max, current);
    private static int Unlock(IntPtr buffer) => ((delegate* unmanaged<IntPtr, int>)Slot(buffer, 4))(buffer);
    private static int SetCurrentLength(IntPtr buffer, uint length) => ((delegate* unmanaged<IntPtr, uint, int>)Slot(buffer, 6))(buffer, length);

    private const uint MfVersion = 0x00020070;

    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);
    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);

    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    private static readonly Guid MF_TRANSCODE_CONTAINERTYPE = new("150ff23f-4abc-478b-ac4f-e1916fba1cac");
    private static readonly Guid MFTranscodeContainerType_MPEG4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFAudioFormat_AAC = new("00001610-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFAudioFormat_PCM = new("00000001-0000-0010-8000-00aa00389b71");
}

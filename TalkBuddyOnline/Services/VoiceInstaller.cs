using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Downloads TalkBuddy's voice files into %LocalAppData%\TalkBuddy\Voice, where TalkBuddy looks for them:
/// Kokoro's speaking model (Apache 2.0, from KokoroSharp's binaries release) and Whisper's listening models
/// (MIT, from whisper.cpp's model repository). Each file arrives as "{name}.part", is checked by size and its
/// first bytes, and only then gets its real name.
/// </summary>
public sealed class VoiceInstaller
{
    public sealed record VoiceFile(string Name, string Url, long Bytes, byte[] Starts, string What);

    // ONNX models are protobuf files that begin with the IR version field (0x08); whisper.cpp models begin "lmgg".
    public static readonly VoiceFile Speaking = new("kokoro-fp16.onnx",
        "https://github.com/Lyrcaxis/KokoroSharpBinaries/releases/download/v2.0.0/kokoro-fp16.onnx", 163_636_560, [0x08], "speaking model");
    public static readonly VoiceFile Listening = new("ggml-base-q5_1.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base-q5_1.bin", 59_707_625, "lmgg"u8.ToArray(), "listening model");
    public static readonly VoiceFile AccurateListening = new("ggml-small-q5_1.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin", 190_085_487, "lmgg"u8.ToArray(), "accurate listening model");

    public static string VoiceRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Voice");

    public static bool Has(VoiceFile file) => File.Exists(Path.Combine(VoiceRoot, file.Name));

    public event Action<string>? Log;
    public event Action<double>? Progress;

    public async Task InstallAsync(IEnumerable<VoiceFile> files, CancellationToken ct)
    {
        Directory.CreateDirectory(VoiceRoot);
        var todo = files.Where(f => !Has(f)).ToList();
        long total = todo.Sum(f => f.Bytes), before = 0;
        foreach (var file in todo)
        {
            await DownloadAsync(file, done => Progress?.Invoke(total > 0 ? (double)(before + done) / total : 0), ct);
            before += file.Bytes;
        }
        Progress?.Invoke(1);
    }

    private async Task DownloadAsync(VoiceFile file, Action<long> progress, CancellationToken ct)
    {
        var final = Path.Combine(VoiceRoot, file.Name);
        var part = final + ".part";
        Log?.Invoke($"Downloading the {file.What} ({file.Bytes / 1_000_000:N0} MB)…");
        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
            {
                http.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy-Online");
                using var watch = new StallWatch(ct);   // a dropped connection fails after a minute instead of waiting forever
                using var resp = await watch.WaitAsync(t => http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, t), "The download server");
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                var buffer = new byte[1 << 16];
                long done = 0; int n; var last = DateTime.MinValue;
                while ((n = await watch.ReadAsync(src, buffer, done)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    done += n;
                    if ((DateTime.UtcNow - last).TotalMilliseconds > 200) { last = DateTime.UtcNow; progress(done); }
                }
            }
            var size = new FileInfo(part).Length;
            if (size != file.Bytes)
                throw new IOException($"The {file.What} arrived as {size / 1_000_000.0:F1} MB instead of {file.Bytes / 1_000_000.0:F1} MB.");
            using (var check = File.OpenRead(part))
            {
                var head = new byte[file.Starts.Length];
                if (check.Read(head) != head.Length || !head.AsSpan().SequenceEqual(file.Starts))
                    throw new InvalidOperationException($"The {file.What} isn't the file TalkBuddy expects, so it wasn't kept.");
            }
            File.Move(part, final, overwrite: false);
            Log?.Invoke($"The {file.What} is ready.");
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }
}

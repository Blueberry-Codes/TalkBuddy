using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using Whisper.net;

namespace TalkBuddy.Services;

/// <summary>
/// TalkBuddy's ears: records from the microphone (16 kHz mono, what Whisper wants) and writes down what was
/// said with Whisper on the processor. Measured on a Ryzen with a game running: the 60 MB "base" model hears
/// six seconds of speech in under two; "small" (190 MB) is more accurate and takes about five.
/// Only ever loads models from local files (<see cref="VoiceFiles"/>).
/// </summary>
public sealed class VoiceIn : IDisposable
{
    private const int Rate = 16000;
    private static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private WaveInEvent? _mic;
    private List<float> _samples = new();
    private static WhisperFactory? _factory;
    private static string? _factoryModel;
    private static readonly SemaphoreSlim FactoryGate = new(1, 1);

    /// <summary>The loudness of the last moment of sound, 0 to 1 (for a level meter). Raised on a recording thread.</summary>
    public event Action<double>? Level;
    /// <summary>Raised when recording stops by itself (the two-minute limit or a lost microphone).</summary>
    public event Action<string>? StoppedOnItsOwn;

    public bool IsRecording { get { lock (_gate) return _mic is not null; } }

    public static bool HasMicrophone
    {
        get { try { return WaveInEvent.DeviceCount > 0; } catch { return false; } }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_mic is not null) return;
            _samples = new List<float>(Rate * 30);
            var mic = new WaveInEvent { WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50 };
            mic.DataAvailable += OnData;
            mic.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null) StoppedOnItsOwn?.Invoke("The microphone stopped: " + e.Exception.Message);
            };
            mic.StartRecording();
            _mic = mic;
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        double sum = 0;
        int n = e.BytesRecorded / 2;
        bool full;
        lock (_gate)
        {
            for (int i = 0; i < n; i++)
            {
                float s = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
                _samples.Add(s);
                sum += s * s;
            }
            full = _samples.Count >= Rate * MaxLength.TotalSeconds;
        }
        Level?.Invoke(n > 0 ? Math.Min(1, Math.Sqrt(sum / n) * 6) : 0);
        if (full) StoppedOnItsOwn?.Invoke("That's two minutes, the most TalkBuddy listens to at once.");
    }

    /// <summary>Stops recording and returns what was recorded (16 kHz mono samples).</summary>
    public float[] Stop()
    {
        WaveInEvent? mic;
        float[] samples;
        lock (_gate)
        {
            mic = _mic; _mic = null;
            samples = _samples.ToArray();
            _samples = new List<float>();
        }
        if (mic is not null)
        {
            try { mic.StopRecording(); } catch { }
            mic.DataAvailable -= OnData;
            mic.Dispose();
        }
        return samples;
    }

    /// <summary>Stops recording and forgets it.</summary>
    public void Cancel() => Stop();

    /// <summary>
    /// Writes down what was said. Empty when it was too short or too quiet to be speech (Whisper tends to
    /// invent "Thank you." for silence, so silence never reaches it).
    /// </summary>
    public static async Task<string> TranscribeAsync(float[] samples, string modelPath, CancellationToken ct = default)
    {
        if (samples.Length < Rate / 3 || !HasSpeech(samples)) return "";
        await FactoryGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is null || !string.Equals(_factoryModel, modelPath, StringComparison.OrdinalIgnoreCase))
            {
                _factory?.Dispose();
                _factory = await Task.Run(() => WhisperFactory.FromPath(modelPath), ct).ConfigureAwait(false);
                _factoryModel = modelPath;
            }
            var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            using var processor = _factory.CreateBuilder().WithLanguage("auto").WithThreads(threads).Build();
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
                text.Append(segment.Text);
            return Tidy(text.ToString());
        }
        finally { FactoryGate.Release(); }
    }

    /// <summary>Some 50 ms window clearly louder than a quiet room.</summary>
    internal static bool HasSpeech(float[] samples)
    {
        const int window = Rate / 20;
        for (int start = 0; start + window <= samples.Length; start += window)
        {
            double sum = 0;
            for (int i = start; i < start + window; i++) sum += samples[i] * samples[i];
            if (Math.Sqrt(sum / window) > 0.02) return true;
        }
        return false;
    }

    private static readonly Regex Markers = new(@"\[[^\]]*\]|\((?:music|silence|applause|laughs?|inaudible|background noise)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Removes Whisper's sound markers ("[BLANK_AUDIO]", "(music)") and spare spaces.</summary>
    internal static string Tidy(string text) => Regex.Replace(Markers.Replace(text, " "), @"\s+", " ").Trim();

    public void Dispose() => Stop();
}

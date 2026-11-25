using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using KokoroSharp;
using KokoroSharp.Processing;
using NAudio.Wave;

namespace TalkBuddy.Services;

/// <summary>
/// TalkBuddy's speaking voice: Kokoro on the processor (about three times faster than real time), played with
/// NAudio. Text goes in a piece at a time; the next piece is made while the current one plays, so long replies
/// start speaking after the first sentence. <see cref="Stop"/> silences everything at once.
/// <para>Only ever loads Kokoro from a local file (<see cref="VoiceFiles.SpeakingModel"/>); KokoroSharp's own
/// download-the-model calls are never used, because TalkBuddy never goes online.</para>
/// </summary>
public sealed class VoiceOut : IDisposable
{
    private sealed record Piece(string Text, string Voice, float Speed, int Generation);

    private readonly Channel<Piece> _queue = Channel.CreateUnbounded<Piece>(new UnboundedChannelOptions { SingleReader = true });
    private readonly object _gate = new();
    private readonly CancellationTokenSource _life = new();
    private KokoroWavSynthesizer? _synth;
    private IWavePlayer? _output;
    private BufferedWaveProvider? _buffer;
    private int _generation;
    private int _pending;          // pieces queued or being made
    private bool _speaking;
    private Task? _worker;
    private readonly Func<IWavePlayer>? _player;
    private static bool _voicesLoaded;
    private static readonly object VoicesGate = new();

    /// <param name="player">Where the sound goes; null = the speakers. Checks pass a silent player.</param>
    public VoiceOut(Func<IWavePlayer>? player = null) => _player = player;

    /// <summary>Raised on the worker thread when speaking starts (true) or ends (false).</summary>
    public event Action<bool>? SpeakingChanged;
    /// <summary>Raised on the worker thread when something goes wrong, in plain words.</summary>
    public event Action<string>? Problem;

    public bool IsSpeaking { get { lock (_gate) return _speaking; } }

    /// <summary>True when Kokoro's model file is on this computer.</summary>
    public static bool Available => VoiceFiles.SpeakingModel() is not null;

    /// <summary>Says <paramref name="text"/> (Markdown is cleaned first) after anything already queued.</summary>
    public void Say(string text, string? voice, float speed = 1f)
    {
        var plain = SpeakableText.Clean(text);
        if (plain.Length == 0) return;
        int gen;
        lock (_gate) gen = _generation;
        foreach (var piece in SpeakableText.Sentences(plain))
        {
            Interlocked.Increment(ref _pending);
            _queue.Writer.TryWrite(new Piece(piece, string.IsNullOrEmpty(voice) ? VoiceFiles.DefaultVoice : voice, Math.Clamp(speed, 0.5f, 2f), gen));
        }
        SetSpeaking(true);
        EnsureWorker();
    }

    /// <summary>Stops speaking now and forgets everything queued.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _generation++;
            _buffer?.ClearBuffer();
        }
        while (_queue.Reader.TryRead(out _)) Interlocked.Decrement(ref _pending);
        CheckFinished();
    }

    private void EnsureWorker()
    {
        lock (_gate)
            _worker ??= Task.Run(() => WorkAsync(_life.Token));
    }

    private async Task WorkAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var piece in _queue.Reader.ReadAllAsync(ct))
            {
                try
                {
                    if (!Current(piece)) continue;
                    var synth = Synthesizer();
                    var voice = KokoroVoiceManager.GetVoice(piece.Voice) ?? KokoroVoiceManager.GetVoice(VoiceFiles.DefaultVoice);
                    var pcm = synth.Synthesize(piece.Text, voice, new KokoroTTSPipelineConfig { Speed = piece.Speed });
                    if (!Current(piece)) continue;
                    lock (_gate)
                    {
                        EnsureOutput();
                        _buffer!.AddSamples(pcm, 0, pcm.Length);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Problem?.Invoke("TalkBuddy couldn't speak that: " + ex.Message);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
                CheckFinished();
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool Current(Piece p) { lock (_gate) return p.Generation == _generation; }

    private KokoroWavSynthesizer Synthesizer()
    {
        if (_synth is not null) return _synth;
        var model = VoiceFiles.SpeakingModel() ?? throw new InvalidOperationException(
            "the voice files aren't on this computer yet. The online helper's Voice card downloads them.");
        lock (VoicesGate)
        {
            if (!_voicesLoaded) { KokoroVoiceManager.LoadVoicesFromPath(VoiceFiles.VoicesFolder); _voicesLoaded = true; }
        }
        _synth = KokoroWavSynthesizer.LoadModel(model);
        return _synth;
    }

    /// <summary>Kokoro makes 24 kHz, 16-bit mono. Called under _gate.</summary>
    private void EnsureOutput()
    {
        if (_output is not null) return;
        _buffer = new BufferedWaveProvider(new WaveFormat(24000, 16, 1))
        {
            BufferDuration = TimeSpan.FromMinutes(10),
            DiscardOnBufferOverflow = true,
        };
        _output = _player?.Invoke() ?? new WaveOutEvent { DesiredLatency = 120 };
        _output.Init(_buffer);
        _output.Play();
        // Notice when the last piece has finished playing.
        _ = Task.Run(async () =>
        {
            while (!_life.IsCancellationRequested)
            {
                await Task.Delay(150);
                CheckFinished();
            }
        });
    }

    private void CheckFinished()
    {
        bool done;
        lock (_gate)
            done = Volatile.Read(ref _pending) <= 0 && (_buffer is null || _buffer.BufferedDuration <= TimeSpan.FromMilliseconds(30));
        if (done) SetSpeaking(false);
    }

    private void SetSpeaking(bool value)
    {
        lock (_gate)
        {
            if (_speaking == value) return;
            _speaking = value;
        }
        SpeakingChanged?.Invoke(value);
    }

    public void Dispose()
    {
        _life.Cancel();
        _queue.Writer.TryComplete();
        lock (_gate)
        {
            try { _output?.Stop(); } catch { }
            _output?.Dispose();
            _output = null;
        }
        // The synthesizer isn't disposed: a piece may still be in the middle of being made, and freeing it
        // under the worker could crash on the way out. The process ending frees it.
    }
}

/// <summary>
/// Speaks a reply while it is still arriving: give it the whole text so far, and it says each finished
/// sentence once (see <see cref="SpeakableText.SafeEnd"/>), then the rest when the reply ends.
/// </summary>
public sealed class StreamingSpeech(VoiceOut voice, string? voiceId, float speed)
{
    private int _consumed;

    public void Update(string soFar)
    {
        int end = SpeakableText.SafeEnd(soFar, _consumed);
        if (end <= _consumed) return;
        voice.Say(soFar[_consumed..end], voiceId, speed);
        _consumed = end;
    }

    /// <summary>The reply is complete: say whatever is left (using the final text).</summary>
    public void Finish(string final)
    {
        if (_consumed < final.Length) voice.Say(final[_consumed..], voiceId, speed);
        _consumed = final.Length;
    }
}

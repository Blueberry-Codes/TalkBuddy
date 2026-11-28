namespace TalkBuddy.Services;

/// <summary>How a hands-free listen ended.</summary>
public enum ListenOutcome
{
    /// <summary>Still listening.</summary>
    Listening,
    /// <summary>The person spoke and then paused: their turn is over.</summary>
    Finished,
    /// <summary>The person spoke for the longest a turn may last (a TV or other voices can keep it "hearing").</summary>
    TooLong,
    /// <summary>Nothing that sounded like speech, for the whole wait.</summary>
    NothingHeard,
}

/// <summary>
/// Tells when someone has finished speaking, from the microphone's loudness alone (Whisper can't). The room's own
/// background level is measured all along, and only sound clearly above it counts as speech, so a fan, air conditioning
/// or rain just raises the bar, and a machine that switches on midway (it holds one level, where a voice rises and falls
/// with every syllable) becomes the room too. Bursts too short to be words (a click, a cough, a door) don't start a turn. A loudness
/// measure can't tell one voice from another, so a TV or people nearby can keep it "hearing": <see cref="Longest"/> ends
/// a turn regardless. Feed it one loudness value (RMS, 0 to 1) per short frame; no audio, no UI.
/// </summary>
public sealed class SpeechDetector
{
    /// <summary>The pause that ends a turn.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(1.5);
    /// <summary>How long to wait for any speech before giving up.</summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(20);
    /// <summary>The longest one turn may be, once speech has started.</summary>
    public TimeSpan Longest { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Sound has to last this long (in total, with only short gaps) before it counts as speech.</summary>
    public TimeSpan Onset { get; init; } = TimeSpan.FromMilliseconds(250);

    // Speech must be this many times louder than the room (6 dB: tried with real speech over a fan, 3x lost the softer
    // half of a sentence), and never quieter than this (a near-silent microphone)
    private const double AboveRoom = 2.0, Quietest = 0.012;

    private double _floor = -1;            // the room's background loudness, as measured so far
    private TimeSpan _elapsed, _loud, _quiet, _speaking;
    private bool _started;
    private readonly List<double> _recent = [];   // loudness over the last SteadyWindow, while hearing something

    // How long, and how even, a sound has to be to count as a machine rather than a voice (spread / average). Speech
    // swings far more than this from syllable to syllable; a fan or air conditioning stays within a few percent.
    private static readonly TimeSpan SteadyWindow = TimeSpan.FromSeconds(2);
    private const double SteadySpread = 0.12;

    private static bool IsSteady(List<double> levels)
    {
        double mean = levels.Average();
        if (mean <= 0) return true;
        double spread = Math.Sqrt(levels.Sum(l => (l - mean) * (l - mean)) / levels.Count);
        return spread / mean < SteadySpread;
    }

    /// <summary>The room's background loudness as measured so far (for the log and checks).</summary>
    public double Floor => Math.Max(_floor, 0);

    /// <summary>Loudness that counts as speech right now.</summary>
    public double Threshold => Math.Max(Quietest, Floor * AboveRoom);

    /// <summary>True once speech has started.</summary>
    public bool HeardSpeech => _started;

    /// <summary>One frame of <paramref name="length"/> at loudness <paramref name="rms"/>; returns whether to keep listening.</summary>
    public ListenOutcome Feed(double rms, TimeSpan length)
    {
        _elapsed += length;
        if (_floor < 0) _floor = rms;                       // the first moment is the room, before anyone speaks
        bool loud = rms > Threshold;

        if (!loud)
        {
            // Quiet: this is the room. Follow it down quickly and up slowly.
            _floor = rms < _floor ? _floor * 0.7 + rms * 0.3 : _floor * 0.98 + rms * 0.02;
            _quiet += length;
            if (!_started && _quiet > TimeSpan.FromMilliseconds(300)) _loud = TimeSpan.Zero;   // a lone burst, forgotten
        }
        else
        {
            _quiet = TimeSpan.Zero;
            _loud += length;
            // Before anyone speaks, a sound that never stops (a loud fan switching on) slowly becomes the room
            if (!_started) _floor = _floor * 0.995 + rms * 0.005;
            if (!_started && _loud >= Onset) _started = true;
        }

        if (_started)
        {
            // A voice rises and falls with every syllable; a fan, air conditioning or a vacuum holds one level. Two seconds
            // that even are a machine switching on: it becomes the room, and the wait for speech goes on.
            _recent.Add(rms);   // frames are all the same length, so the window is a count of them
            int window = Math.Max(1, (int)Math.Round(SteadyWindow.TotalSeconds / length.TotalSeconds));
            if (_recent.Count > window) _recent.RemoveAt(0);
            if (_recent.Count == window && IsSteady(_recent))
            {
                _floor = _recent.Average();
                _started = false;
                _loud = _quiet = _speaking = TimeSpan.Zero;
                _recent.Clear();
                return _elapsed >= Wait ? ListenOutcome.NothingHeard : ListenOutcome.Listening;
            }
            _speaking += length;
            if (_quiet >= Pause) return ListenOutcome.Finished;
            if (_speaking >= Longest) return ListenOutcome.TooLong;
            return ListenOutcome.Listening;
        }
        return _elapsed >= Wait ? ListenOutcome.NothingHeard : ListenOutcome.Listening;
    }
}

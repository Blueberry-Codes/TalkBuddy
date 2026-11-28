using System.Diagnostics;

namespace TalkBuddy.Services;

/// <summary>
/// How long a picture or video description may keep someone waiting. There is no fixed time limit, because a computer
/// without a graphics card writes a few words a second where an RTX 5070 writes eighty: the chat model may take as long
/// as it needs while it keeps writing (or thinking), and the wait ends only when it goes quiet or never stops.
/// </summary>
/// <param name="FirstSign">Allowed before the first word or thought. Reading a long soul prompt on a processor, or an
/// outside chat server thinking without showing it, can take minutes.</param>
/// <param name="Quiet">Allowed between words once it has started.</param>
/// <param name="Longest">The whole description: only for a model that keeps writing and never finishes.</param>
public sealed record DescriptionPatience(TimeSpan FirstSign, TimeSpan Quiet, TimeSpan Longest)
{
    // A description is about 100 to 200 tokens: even at 1 token a second it finishes well inside the ceiling
    public static DescriptionPatience Usual { get; } = new(TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10));
}

/// <summary>Watches one description being written: <see cref="Heard"/> for every word or thought, then ask whether time is up.</summary>
public sealed class DescriptionWatch
{
    private readonly DescriptionPatience _patience;
    private readonly Func<TimeSpan> _now;
    private long _lastSignTicks = -1;   // when the latest word or thought came, as _now() ticks; -1 = nothing yet

    /// <param name="patience">How long to wait.</param>
    /// <param name="now">Time since the start (checks pass their own clock; normally a stopwatch).</param>
    public DescriptionWatch(DescriptionPatience patience, Func<TimeSpan>? now = null)
    {
        _patience = patience;
        if (now is null)
        {
            var clock = Stopwatch.StartNew();
            now = () => clock.Elapsed;
        }
        _now = now;
    }

    /// <summary>A word or a thought arrived (called on the backend's thread).</summary>
    public void Heard() => Interlocked.Exchange(ref _lastSignTicks, _now().Ticks);

    /// <summary>True once anything has arrived.</summary>
    public bool HeardAnything => Interlocked.Read(ref _lastSignTicks) >= 0;

    /// <summary>How long until it would give up if nothing more arrives (zero = time is up).</summary>
    public TimeSpan Remaining
    {
        get
        {
            var now = _now();
            var last = Interlocked.Read(ref _lastSignTicks);
            var quietEnds = last < 0 ? _patience.FirstSign : TimeSpan.FromTicks(last) + _patience.Quiet;
            var end = quietEnds < _patience.Longest ? quietEnds : _patience.Longest;
            return end > now ? end - now : TimeSpan.Zero;
        }
    }

    /// <summary>True when it has gone quiet for too long, or has written for longer than any description needs.</summary>
    public bool TimeIsUp => Remaining == TimeSpan.Zero;
}

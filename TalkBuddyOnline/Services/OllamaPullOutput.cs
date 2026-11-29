using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Sorts what <c>ollama pull</c> prints. Ollama redraws its whole display many times a second (every layer's line, and a
/// spinner beside "pulling manifest"), so nearly all of its output is the same lines again. Progress goes to the
/// window's progress bar; the log gets each step once (one line per finished layer). Called from two reader threads.
/// </summary>
public sealed class OllamaPullOutput
{
    private static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled);
    // "pulling 8eeb52dfb3bb...  13% ▕██      ▏ 627 MB/4.7 GB  47 MB/s  1m27s" (newer versions put ":" after the id)
    private static readonly Regex Layer = new(@"^pulling (?<id>[0-9a-f]{6,})\S*\s+(?<pct>\d{1,3})%(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex Size = new(@"(?<n>\d+(?:\.\d+)?)\s*(?<u>[KMGT]?B)\b(?!/s)", RegexOptions.Compiled);
    private static readonly Regex Speed = new(@"\d+(?:\.\d+)?\s*[KMGT]?B/s", RegexOptions.Compiled);
    private static readonly Regex TimeLeft = new(@"(?<![\w.])(?:\d+h)?(?:\d+m)?\d+s\b", RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double Done, double Total)> _layers = new(StringComparer.Ordinal);

    public readonly record struct Progress(double Percent, string Text);

    /// <summary>
    /// One printed line: a line for the log (null when it was logged before), and the download's progress over all its
    /// layers (null when the line isn't about progress).
    /// </summary>
    public (string? Log, Progress? Progress) Read(string raw)
    {
        var line = Clean(raw);
        if (line.Length == 0) return (null, null);

        var m = Layer.Match(line);
        if (!m.Success)
        {
            lock (_gate) return (_logged.Add(line) ? line : null, null);
        }

        var id = m.Groups["id"].Value;
        int pct = Math.Clamp(int.Parse(m.Groups["pct"].Value, CultureInfo.InvariantCulture), 0, 100);
        var rest = m.Groups["rest"].Value;
        var sizes = Size.Matches(rest).Select(s => Bytes(s.Groups["n"].Value, s.Groups["u"].Value)).ToList();
        // In progress: "627 MB/4.7 GB"; finished: only "4.7 GB"
        double total = sizes.Count switch { 0 => 0, 1 => sizes[0], _ => sizes[1] };
        double done = pct >= 100 ? total : sizes.Count >= 2 ? sizes[0] : total * pct / 100;

        lock (_gate)
        {
            _layers[id] = (done, total);
            double all = _layers.Values.Sum(l => l.Total), got = _layers.Values.Sum(l => l.Done);
            double percent = all > 0 ? 100 * got / all : pct;

            var text = all > 0 ? $"{Format(got)} of {Format(all)}" : $"{pct}%";
            if (pct < 100)
            {
                if (Speed.Match(rest) is { Success: true } speed) text += " · " + speed.Value;
                if (TimeLeft.Match(rest) is { Success: true } left) text += $" · about {left.Value} left";
            }

            string? log = pct >= 100 && _logged.Add("layer " + id)
                ? $"pulling {(id.Length > 12 ? id[..12] : id)}: {(total > 0 ? Format(total) : "done")}"
                : null;
            return (log, new Progress(Math.Clamp(percent, 0, 100), text));
        }
    }

    /// <summary>The line without colour codes, cursor moves, spinner dots or the progress bar's blocks.</summary>
    internal static string Clean(string raw)
    {
        var line = Ansi.Replace(raw, "");
        var kept = new System.Text.StringBuilder(line.Length);
        foreach (var c in line)
        {
            if (c is >= '⠀' and <= '⣿') continue;   // the spinner (Braille dots)
            if (c is >= '▀' and <= '▟') continue;   // the bar's blocks and its ends
            if (c < ' ' && c != '\t') continue;               // ESC left over, bells and the like
            kept.Append(c);
        }
        return Regex.Replace(kept.ToString(), @"\s{2,}", " ").Trim();
    }

    private static double Bytes(string number, string unit)
    {
        double n = double.Parse(number, CultureInfo.InvariantCulture);
        return n * unit switch { "KB" => 1e3, "MB" => 1e6, "GB" => 1e9, "TB" => 1e12, _ => 1 };
    }

    private static string Format(double bytes) => bytes switch
    {
        >= 1e9 => (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1e6 => (bytes / 1e6).ToString("0", CultureInfo.InvariantCulture) + " MB",
        >= 1e3 => (bytes / 1e3).ToString("0", CultureInfo.InvariantCulture) + " KB",
        _ => bytes.ToString("0", CultureInfo.InvariantCulture) + " B",
    };
}

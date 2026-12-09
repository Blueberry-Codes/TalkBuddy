using System.Diagnostics;

namespace TalkBuddy.Services;

/// <summary>
/// Asks an engine program (sd-server, llama-server) which options it knows by reading its <c>--help</c>, once
/// per build (path and file time). Shared with the online helper (linked into TalkBuddyOnline.csproj), so both
/// apps agree on what an installed engine can do. No network: it only runs the program on this computer.
/// </summary>
public static class EngineHelp
{
    private static readonly Dictionary<string, string> HelpText = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when the program lists <paramref name="option"/> in its help. A program that is missing or can't
    /// answer within 10 s counts as not knowing it.
    /// </summary>
    public static bool Knows(string exe, string option) => Help(exe).Contains(option, StringComparison.Ordinal);

    /// <summary>Picture engines without <c>--api-key</c> (before master-1206) run with no key: any program on
    /// this computer, or a web page that finds the port, could use them while they run.</summary>
    public static bool PictureEngineTakesKey(string sdServer) => Knows(sdServer, "--api-key");

    private static string Help(string exe)
    {
        string id;
        try { id = exe + "|" + File.GetLastWriteTimeUtc(exe).Ticks; } catch { return ""; }
        lock (HelpText) if (HelpText.TryGetValue(id, out var known)) return known;
        string text = "";
        bool answered = false;
        try
        {
            if (File.Exists(exe))
            {
                var psi = new ProcessStartInfo(exe, "--help")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                };
                using var p = Process.Start(psi);
                if (p is not null)
                {
                    var output = p.StandardOutput.ReadToEndAsync();
                    var errors = p.StandardError.ReadToEndAsync();
                    if (p.WaitForExit(10_000) && Task.WaitAll([output, errors], 2_000)) { text = output.Result + errors.Result; answered = true; }
                    else try { p.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch { /* can't ask: treated as knowing nothing, the old behaviour */ }
        // Only a real answer is remembered: a program that was slow this once (a virus scan of a fresh
        // install) is asked again next time, rather than running without its key all session.
        if (answered) lock (HelpText) HelpText[id] = text;
        return text;
    }
}

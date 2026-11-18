using System.Text.RegularExpressions;

namespace TalkBuddy.Helpers;

internal static class AppHelpers
{
    internal static string TruncateName(string name, int max = 26)
        => name.Length <= max ? name : name[..max] + "…";

    // Converts an arbitrary display name into a safe lowercase filename stem.
    // Used when saving soul files (SoulForge, SoulManager).
    internal static string ToSafeStem(string name)
    {
        var stem = Regex.Replace((name ?? "").ToLowerInvariant(), @"[^\w]", "_");
        if (string.IsNullOrWhiteSpace(stem.Trim('_'))) stem = "soul";   // all-symbol names would otherwise collide as "___"
        if (stem.Length > 60) stem = stem[..60];
        // Windows reserved device names (CON, PRN, AUX, NUL, COM1-9, LPT1-9) cannot be file names.
        if (Regex.IsMatch(stem, @"^(con|prn|aux|nul|com[1-9]|lpt[1-9])$")) stem += "_soul";
        return stem;
    }
}

using System.Text.RegularExpressions;

namespace TalkBuddy.Helpers;

internal static class AppHelpers
{
    internal static string TruncateName(string name, int max = 26)
        => name.Length <= max ? name : name[..max] + "…";

    // Converts an arbitrary display name into a safe lowercase filename stem.
    // Used when saving soul files (SoulForge, SoulManager).
    internal static string ToSafeStem(string name)
        => Regex.Replace(name.ToLowerInvariant(), @"[^\w]", "_");
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TalkBuddy.Services;

/// <summary>
/// Turns a reply (simple Markdown) into words worth saying, a sentence or two at a time. Pure text work, no
/// audio, so it can be checked on its own. Code is never read out; links become "a link"; emoji are dropped.
/// </summary>
public static class SpeakableText
{
    private static readonly Regex CodeBlock = new(@"```[\s\S]*?(?:```|$)", RegexOptions.Compiled);
    private static readonly Regex InlineCode = new(@"`([^`\n]*)`", RegexOptions.Compiled);
    private static readonly Regex Link = new(@"!?\[([^\]]*)\]\([^)\s]*\)", RegexOptions.Compiled);
    private static readonly Regex Url = new(@"https?://\S+", RegexOptions.Compiled);
    private static readonly Regex LineStart = new(@"(?m)^[ \t]{0,3}(?:#{1,6}[ \t]+|>[ \t]?|[-*+][ \t]+|\d{1,3}[.)][ \t]+)", RegexOptions.Compiled);
    private static readonly Regex Rule = new(@"(?m)^[ \t]*(?:[-*_][ \t]*){3,}$", RegexOptions.Compiled);
    private static readonly Regex Emphasis = new(@"(\*\*|__|\*|_|~~)(?=\S)(.+?)(?<=\S)\1", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"[ \t ]+", RegexOptions.Compiled);

    /// <summary>Plain words for <paramref name="text"/>.</summary>
    public static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        text = text.Replace("\r\n", "\n");
        text = CodeBlock.Replace(text, "\nThere's some code on screen.\n");
        text = InlineCode.Replace(text, "$1");
        text = Link.Replace(text, "$1");
        text = Url.Replace(text, "a link");
        text = Rule.Replace(text, "\n");
        text = LineStart.Replace(text, "");
        text = Emphasis.Replace(text, "$2");
        text = Emphasis.Replace(text, "$2");   // nested (***bold italic***)
        text = text.Replace("|", ", ");

        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            // Emoji and pictographs (and their joiners and variation selectors) aren't spoken.
            if (cat == UnicodeCategory.OtherSymbol || cat == UnicodeCategory.Surrogate || cat == UnicodeCategory.PrivateUse) continue;
            if (rune.Value is 0x200D or 0xFE0F or 0xFE0E) continue;
            if (rune.Value is >= 0x1F000 and <= 0x1FAFF) continue;
            sb.Append(rune.ToString());
        }
        text = sb.ToString().Replace("*", "").Replace("#", " ").Replace("~", "");

        // One line per sentence-ish piece; tidy spacing.
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = Spaces.Replace(raw, " ").Trim();
            if (line.Length == 0) continue;
            // A heading or list item without end punctuation still ends a thought.
            if (!".!?:;,…".Contains(line[^1])) line += ".";
            lines.Add(line);
        }
        return string.Join(" ", lines);
    }

    private static readonly Regex SentenceEnd = new(@"[.!?…]+[""'”’)\]]*(?=\s|$)", RegexOptions.Compiled);
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
        { "mr", "mrs", "ms", "dr", "st", "vs", "etc", "e.g", "i.e", "approx", "no", "fig", "jr", "sr" };

    /// <summary>
    /// Splits plain text into pieces of whole sentences, each at most about <paramref name="maxChars"/> long
    /// (Kokoro sounds best a sentence or a few at a time). The first piece is kept short so speaking starts soon.
    /// </summary>
    public static List<string> Sentences(string plain, int maxChars = 280)
    {
        var sentences = new List<string>();
        int start = 0;
        foreach (Match m in SentenceEnd.Matches(plain))
        {
            int end = m.Index + m.Length;
            var word = LastWord(plain, m.Index);
            if (m.Value == "." && Abbreviations.Contains(word)) continue;
            var s = plain[start..end].Trim();
            if (s.Length > 0) sentences.Add(s);
            start = end;
        }
        var rest = plain[start..].Trim();
        if (rest.Length > 0) sentences.Add(rest);

        var pieces = new List<string>();
        var current = new StringBuilder();
        foreach (var s in sentences)
        {
            foreach (var part in SplitLong(s, maxChars))
            {
                int limit = pieces.Count == 0 ? 120 : maxChars;   // start speaking soon
                if (current.Length > 0 && current.Length + 1 + part.Length > limit)
                {
                    pieces.Add(current.ToString());
                    current.Clear();
                }
                if (current.Length > 0) current.Append(' ');
                current.Append(part);
            }
        }
        if (current.Length > 0) pieces.Add(current.ToString());
        return pieces;
    }

    private static string LastWord(string text, int dotIndex)
    {
        int i = dotIndex - 1;
        while (i >= 0 && (char.IsLetter(text[i]) || text[i] == '.')) i--;
        return text[(i + 1)..dotIndex].TrimEnd('.');
    }

    /// <summary>A run-on sentence longer than <paramref name="max"/> is cut at commas, then at spaces.</summary>
    private static IEnumerable<string> SplitLong(string s, int max)
    {
        while (s.Length > max)
        {
            int cut = s.LastIndexOfAny([',', ';', ':'], max);
            if (cut < max / 3) cut = s.LastIndexOf(' ', max);
            if (cut <= 0) cut = max;
            yield return s[..(cut + 1)].Trim();
            s = s[(cut + 1)..].Trim();
        }
        if (s.Length > 0) yield return s;
    }

    /// <summary>
    /// For speaking while a reply is still arriving: how much of <paramref name="soFar"/> (from
    /// <paramref name="consumed"/>) is finished and safe to say now. Stops before an unclosed code block and
    /// before the last, possibly unfinished sentence. Returns the end index (exclusive) of the safe part.
    /// </summary>
    public static int SafeEnd(string soFar, int consumed)
    {
        if (consumed >= soFar.Length) return consumed;
        int limit = soFar.Length;
        // Inside an unfinished ``` block: wait until it closes (it becomes one "code on screen" line).
        int fences = 0, lastFence = -1;
        for (int i = soFar.IndexOf("```", consumed, StringComparison.Ordinal); i >= 0; i = soFar.IndexOf("```", i + 3, StringComparison.Ordinal))
        {
            fences++; lastFence = i;
        }
        if (fences % 2 == 1) limit = lastFence;

        int best = consumed;
        // A paragraph break always ends a thought.
        int para = soFar.LastIndexOf("\n\n", Math.Max(limit - 1, consumed), Math.Max(0, limit - consumed), StringComparison.Ordinal);
        if (para >= consumed) best = para + 2;
        foreach (Match m in SentenceEnd.Matches(soFar[..limit], consumed))
        {
            int end = m.Index + m.Length;
            if (end >= limit) break;                                   // nothing after it yet: may continue
            if (!char.IsWhiteSpace(soFar[end])) continue;
            if (m.Value == "." && Abbreviations.Contains(LastWord(soFar, m.Index))) continue;
            best = Math.Max(best, end);
        }
        return best;
    }
}

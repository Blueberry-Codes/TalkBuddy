using System.Text.RegularExpressions;

namespace TalkBuddy.Services;

/// <summary>
/// Reads a few plain self-reports out of the person's own message. This reader does not call the chat model.
/// <see cref="FactPull"/> may ask the loaded model later, on a message this reader did not cover.
/// A story, a quote, or a scene is left alone.
/// Nothing here is saved. The person accepts a suggestion before it becomes a fact.
/// </summary>
public static class FactSuggest
{
    /// <summary>One possible fact, in the words the person used. Subject is always "you".</summary>
    public readonly record struct Offer(string Subject, string Property, string Value, string Source, bool Past);

    private static readonly string[] PlayWords =
    [
        "roll", "rolls", "attack", "attacks", "cast", "casts", "swing", "swings",
        "sword", "spell", "spells", "goblin", "dungeon", "dice", "damage", "dragon", "blade",
    ];

    private static readonly string[] QuestionWords =
    [
        "who", "what", "where", "when", "why", "how", "which", "whose",
        "do", "does", "did", "can", "could", "would", "should", "is", "are", "was", "were",
    ];

    private static readonly Regex FavoritePattern = new(
        @"\bmy\s+(favou?rite)\s+([A-Za-z]+(?:\s+[A-Za-z]+){0,3})\s+is\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<Offer> FromMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return [];
        var text = Normalize(message);
        if (text.Length == 0 || text.Length > 400) return [];
        if (IsScene(text)) return [];

        var sentences = Split(text);
        if (sentences.Count == 0 || sentences.Count > 2) return [];

        var offers = new List<Offer>();
        foreach (var sentence in sentences)
        {
            if (sentence.Question) continue;
            if (Read(sentence.Text) is { } offer) offers.Add(offer);
        }
        return offers;
    }

    private readonly record struct Sentence(string Text, bool Question);

    private static string Normalize(string text)
    {
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '\u2019' or '\u2018') chars[i] = '\'';
        }
        return new string(chars).Trim();
    }

    /// <summary>A story, a quoted line, or a fight. The model is not asked about these either.</summary>
    internal static bool IsScene(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains('*') || text.Contains('"') || text.Contains('\u201C') || text.Contains('\u201D')
            || text.Contains('«') || text.Contains('»'))
            return true;
        return LooksLikePlay(text);
    }

    private static bool LooksLikePlay(string text)
    {
        var lower = text.ToLowerInvariant();
        foreach (var word in PlayWords)
        {
            if (HasWord(lower, word)) return true;
        }
        return false;
    }

    private static List<Sentence> Split(string text)
    {
        var list = new List<Sentence>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is not ('.' or '!' or '?')) continue;
            int end = i;
            while (end < text.Length && text[end] is '.' or '!' or '?') end++;
            bool boundary = end >= text.Length || char.IsWhiteSpace(text[end]);
            if (!boundary) continue;
            var sentence = text[start..i].Trim();
            if (sentence.Length > 0) list.Add(new Sentence(sentence, c == '?'));
            start = end;
            i = end - 1;
        }
        var tail = text[start..].Trim();
        if (tail.Length > 0) list.Add(new Sentence(tail, false));
        return list;
    }

    private static Offer? Read(string sentence)
    {
        if (Asks(sentence)) return null;
        var lower = sentence.ToLowerInvariant();
        // ToLowerInvariant can change length for a few letters. Indexes would then point at the wrong place.
        bool indexes = lower.Length == sentence.Length;
        if (indexes && TryName(sentence, lower, out var offer)) return offer;
        if (indexes && TryPhrase(sentence, lower, "i used to live in", "lives in", past: true, maxWords: 12, dropNow: false, out offer)) return offer;
        if (indexes && TryPhrase(sentence, lower, "i live in", "lives in", past: false, maxWords: 12, dropNow: true, out offer)) return offer;
        if (indexes && TryPhrase(sentence, lower, "i'm from", "from", past: false, maxWords: 12, dropNow: false, out offer)) return offer;
        if (indexes && TryPhrase(sentence, lower, "i am from", "from", past: false, maxWords: 12, dropNow: false, out offer)) return offer;
        if (TryFavorite(sentence, out offer)) return offer;
        if (indexes && TryPhrase(sentence, lower, "i prefer", "prefer", past: false, maxWords: 8, dropNow: false, cutComma: false, out offer)) return offer;
        return null;
    }

    private static bool Asks(string sentence)
    {
        var first = sentence.Split(' ', 2)[0].Trim().Trim(',', '.', '!', '?', ':', ';', '"').ToLowerInvariant();
        return QuestionWords.Contains(first);
    }

    private static bool TryName(string sentence, string lower, out Offer offer)
    {
        offer = default;
        int nameAt = PhraseAt(lower, "my name is");
        int callAt = PhraseAt(lower, "call me");
        int at;
        string phrase;
        if (nameAt >= 0 && (callAt < 0 || nameAt <= callAt))
        {
            at = nameAt;
            phrase = "my name is";
        }
        else if (callAt >= 0)
        {
            at = callAt;
            phrase = "call me";
        }
        else return false;

        var value = TakeValue(sentence, at + phrase.Length, 4, dropNow: false, cutComma: true);
        if (value.Length == 0) return false;
        offer = new Offer("you", "name", value, sentence, false);
        return true;
    }

    private static bool TryPhrase(string sentence, string lower, string phrase, string property, bool past,
        int maxWords, bool dropNow, out Offer offer) =>
        TryPhrase(sentence, lower, phrase, property, past, maxWords, dropNow, cutComma: true, out offer);

    private static bool TryPhrase(string sentence, string lower, string phrase, string property, bool past,
        int maxWords, bool dropNow, bool cutComma, out Offer offer)
    {
        offer = default;
        int at = PhraseAt(lower, phrase);
        if (at < 0) return false;
        var value = TakeValue(sentence, at + phrase.Length, maxWords, dropNow, cutComma);
        if (value.Length == 0) return false;
        offer = new Offer("you", property, value, sentence, past);
        return true;
    }

    private static bool TryFavorite(string sentence, out Offer offer)
    {
        offer = default;
        var match = FavoritePattern.Match(sentence);
        if (!match.Success) return false;
        var property = MemoryStore.Clean(match.Groups[1].Value + " " + match.Groups[2].Value);
        var value = TakeValue(sentence, match.Groups[3].Index, 8, dropNow: false, cutComma: true);
        if (property.Length == 0 || value.Length == 0) return false;
        offer = new Offer("you", property, value, sentence, false);
        return true;
    }

    private static int PhraseAt(string lower, string phrase)
    {
        int start = 0;
        while ((start = lower.IndexOf(phrase, start, StringComparison.Ordinal)) >= 0)
        {
            int end = start + phrase.Length;
            bool left = start == 0 || !char.IsLetter(lower[start - 1]);
            bool right = end >= lower.Length || !char.IsLetter(lower[end]);
            if (left && right) return start;
            start = end > start ? end : start + 1;
        }
        return -1;
    }

    private static string TakeValue(string sentence, int start, int maxWords, bool dropNow, bool cutComma)
    {
        if ((uint)start > (uint)sentence.Length) return "";
        var slice = sentence[start..].Trim();
        int cut = -1;
        if (cutComma)
        {
            int comma = slice.IndexOf(',');
            if (comma >= 0) cut = comma;
        }
        int and = slice.IndexOf(" and ", StringComparison.OrdinalIgnoreCase);
        if (and >= 0 && (cut < 0 || and < cut)) cut = and;
        if (cut >= 0) slice = slice[..cut];
        slice = MemoryStore.Clean(slice);
        if (dropNow && slice.Equals("now", StringComparison.OrdinalIgnoreCase)) return "";
        if (dropNow && slice.EndsWith(" now", StringComparison.OrdinalIgnoreCase))
            slice = MemoryStore.Clean(slice[..^4]);
        if (slice.Length == 0) return "";
        var words = slice.Split(' ');
        if (maxWords > 0 && words.Length > maxWords)
            slice = string.Join(' ', words.Take(maxWords));
        return slice.Trim().TrimEnd(',', ';', ':');
    }

    private static bool HasWord(string text, string word)
    {
        int start = 0;
        while ((start = text.IndexOf(word, start, StringComparison.Ordinal)) >= 0)
        {
            int end = start + word.Length;
            bool left = start == 0 || !char.IsLetter(text[start - 1]);
            bool right = end >= text.Length || !char.IsLetter(text[end]);
            if (left && right) return true;
            start = end;
        }
        return false;
    }
}

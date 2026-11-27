using System.Text;
using System.Text.RegularExpressions;

namespace TalkBuddy.Services;

/// <summary>What the Video Studio asks to have written: the person's words, the kind of clip and what it starts from.</summary>
/// <param name="Words">What the person typed.</param>
/// <param name="Mode">describe, picture, firstlast or keep (the Video Studio's tabs).</param>
/// <param name="Seconds">How long the new part of the clip is.</param>
/// <param name="Before">Keep going: the words the earlier part was filmed from, when known.</param>
/// <param name="StartPicture">What the start (or first) picture shows, when its words are known.</param>
/// <param name="EndPicture">First and last: what the last picture shows, when its words are known.</param>
public sealed record VideoDescribeRequest(string Words, string Mode, double Seconds,
    string? Before = null, string? StartPicture = null, string? EndPicture = null);

/// <summary>
/// The answer: the description to film (null means "film the person's own words"), who wrote it
/// (for the take's caption) and, when nothing was written, a short plain reason.
/// </summary>
public sealed record VideoDescription(string? Text, string? By, string? Note = null);

/// <summary>
/// Prompt enhancement for the Video Studio (Settings, Pictures, "Prompt enhancement"): the brief the chat model
/// gets. Video models follow detailed, ordered descriptions far better than short ideas (LTX-2's makers say its
/// results depend heavily on the prompting style), and a plain idea like "the cat turns and meows" made LTX-2.3
/// give the cat a human face until the cat's own features were spelled out (2026-11-27). No UI, no model calls.
/// </summary>
public static class VideoPromptWriter
{
    /// <summary>Descriptions at least this long are already detailed and are filmed as written.</summary>
    public const int DetailedWords = 60;

    /// <summary>True for the settings that rewrite: "Soul" and "Professional".</summary>
    public static bool IsOn(string? setting) => setting is "Soul" or "Professional";

    /// <summary>True when the words are long enough to film as they are (also a rewritten description put back in the box).</summary>
    public static bool AlreadyDetailed(string words) =>
        Regex.Matches(words ?? "", @"\S+").Count >= DetailedWords;

    private const string Shape =
        "Describe one continuous shot, in this order: the main subject and exactly how it looks; what happens, step by step, " +
        "in the order it happens; the setting; how the camera frames and moves; the light, colours and mood. " +
        "Use plain, concrete words in the present tense. Keep everything they asked for and add nothing that contradicts it. " +
        // Said abstractly, the writer didn't act on it and LTX-2.3 still gave a cat a person's face and posture (seed 42,
        // 2026-11-27); naming the animal's own features is what kept it a cat
        "Animals look and move like real animals: name their own features (such as fur, whiskers, ears, eyes, paws, tail) " +
        "and have them sit, stand and move the way that animal really does, never like a person, unless the person asks otherwise. " +
        "Keep to what can happen in the clip's few seconds.";

    // 80 to 120 words: comfortably past DetailedWords, so a description put back with "Reuse words" and trimmed
    // a little is still filmed as written instead of being rewritten again
    private const string Professional =
        "You write descriptions for a video generation model. Rewrite the person's idea as one flowing paragraph. " + Shape +
        " Write 80 to 120 words, no lists, no headings. Reply with the description only.";

    private const string Soul =
        "Someone asked you to film a short video clip. Write the shot description you would give the camera crew, in your own " +
        "voice and taste, so the clip feels like yours. " + Shape +
        " One paragraph of 80 to 120 words. Reply with the description only: no greeting, no explanation, no lists.";

    /// <summary>The system prompt: a neutral writer, or the soul's own prompt with the brief after it.</summary>
    public static string Instruction(bool bySoul, string? soulPrompt) =>
        bySoul ? ((soulPrompt ?? "").Trim() + "\n\n" + Soul).Trim() : Professional;

    /// <summary>The message the writer answers: the person's words with what the clip starts from and how long it is.</summary>
    public static string Request(VideoDescribeRequest r)
    {
        var length = $"The clip lasts about {Math.Max(1, (int)Math.Round(r.Seconds))} seconds.";
        var s = new StringBuilder();
        switch (r.Mode)
        {
            case "picture":
                s.Append("The clip starts from a picture the person chose");
                s.Append(Known(r.StartPicture) is { } shows ? $" (it shows: {shows})" : " (you can't see it)");
                s.Append(". Describe what happens from there. Describe how things look only as far as needed, so nothing contradicts the picture. ");
                s.Append(length).Append("\nWhat happens: ").Append(r.Words.Trim());
                break;
            case "firstlast":
                s.Append("The clip starts on one picture");
                if (Known(r.StartPicture) is { } first) s.Append($" (it shows: {first})");
                s.Append(" and ends exactly on another");
                if (Known(r.EndPicture) is { } last) s.Append($" (it shows: {last})");
                s.Append(". Describe how it gets from the first to the last. ");
                s.Append(length).Append("\nWhat happens: ").Append(r.Words.Trim());
                break;
            case "keep":
                s.Append("This clip continues an earlier one from its last frame");
                if (Known(r.Before) is { } before) s.Append($". The earlier part: {before}");
                s.Append(". Describe only what happens next, with everyone and everything looking the same as before. ");
                s.Append(length).Append("\nWhat happens next: ").Append(r.Words.Trim());
                break;
            default:
                s.Append(length).Append("\nVideo to film: ").Append(r.Words.Trim());
                break;
        }
        return s.ToString();
    }

    private static string? Known(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length > 600 ? text[..600].TrimEnd() + "…" : text.Trim();
}

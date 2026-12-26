using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TalkBuddy.Services;

/// <summary>
/// Asks the loaded chat model for a few facts the short reader missed.
/// The request is one more turn on the conversation that just finished, so the engine keeps that conversation cached.
/// Nothing here is saved. The person accepts a suggestion before it becomes a fact.
/// </summary>
public static class FactPull
{
    /// <summary>Longer than this is a paste, and it is left alone.</summary>
    public const int MaxMessageChars = 1200;

    /// <summary>The model is stopped after this many tokens. A few short facts fit. A long think does not.</summary>
    public const int MaxTokens = 150;

    /// <summary>At most this many facts from one reply.</summary>
    public const int MaxFacts = 4;

    /// <summary>One request for every this many messages that still look like a self-report.</summary>
    public const int Every = 3;

    private static readonly Regex Marker = new(
        @"\b(i|i'm|im|i've|my|mine)\b|call me|remember",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>True when the message is worth a model request: a self-report, and not a scene or a question.</summary>
    public static bool ShouldAsk(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var text = message.Trim();
        if (text.Length > MaxMessageChars) return false;
        if (text.Length < 8) return false;
        if (FactSuggest.IsScene(text)) return false;
        if (QuestionOnly(text)) return false;
        if (text.Contains("my character", StringComparison.OrdinalIgnoreCase)
            || text.Contains("the character", StringComparison.OrdinalIgnoreCase))
            return false;
        return Marker.IsMatch(text);
    }

    /// <summary>
    /// True when <see cref="ShouldAsk"/> is true and the short reader did not already cover the message.
    /// A sentence joined with "and" still has a second fact the short reader cuts off.
    /// </summary>
    public static bool NeedsModel(string? message)
    {
        if (!ShouldAsk(message)) return false;
        if (FactSuggest.FromMessage(message).Count == 0) return true;
        return message!.Contains(" and ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True on the 1st, 4th, 7th... message that needs a model, counting from 1.</summary>
    public static bool Due(int seen) => seen > 0 && seen % Every == 1;

    /// <summary>The extra turn. It names the person's message again so a story in the soul's reply is left out.</summary>
    public static string Instruction(string message) =>
        "Look only at this message from me:\n" + message.Trim() + "\n\n"
        + "List facts about me, the person who typed it. Skip the story, the scene, and anything you said. "
        + "Use an empty list when there is nothing to keep. "
        + "Each fact has a short property, the value in my words, and past true only when I said it used to be true.";

    /// <summary>llama-server turns this into a grammar. A build that refuses it is asked once without it.</summary>
    public static JsonObject ResponseFormat() => new()
    {
        ["type"] = "json_schema",
        ["json_schema"] = new JsonObject
        {
            ["name"] = "memory_facts",
            ["strict"] = true,
            ["schema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["facts"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["property"] = new JsonObject { ["type"] = "string" },
                                ["value"] = new JsonObject { ["type"] = "string" },
                                ["past"] = new JsonObject { ["type"] = "boolean" },
                            },
                            ["required"] = new JsonArray("property", "value", "past"),
                        },
                    },
                },
                ["required"] = new JsonArray("facts"),
            },
        },
    };

    /// <summary>Facts from the model's JSON. A story subject, an empty row, or broken JSON is left out. Subject is always "you".</summary>
    public static IReadOnlyList<FactSuggest.Offer> Parse(string? json, string source)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        JsonNode? node;
        try { node = JsonNode.Parse(StripFence(json)); }
        catch (System.Text.Json.JsonException) { return []; }
        catch (FormatException) { return []; }
        var facts = node switch
        {
            JsonObject obj => obj["facts"] as JsonArray,
            JsonArray arr => arr,
            _ => null,
        };
        if (facts is null) return [];

        var sourceLine = MemoryStore.Clean(source);
        if (sourceLine.Length > 500) sourceLine = sourceLine[..500];
        var list = new List<FactSuggest.Offer>();
        foreach (var item in facts)
        {
            if (list.Count >= MaxFacts) break;
            if (item is not JsonObject row) continue;
            if (!AboutThePerson(row)) continue;
            var property = Cut(MemoryStore.Clean(ReadString(row, "property")), 40);
            var value = Cut(MemoryStore.Clean(ReadString(row, "value")), 120);
            if (property.Length == 0 || value.Length == 0) continue;
            var line = sourceLine.Length > 0 ? sourceLine : value;
            list.Add(new FactSuggest.Offer("you", property, value, line, ReadPast(row)));
        }
        return list;
    }

    private static bool AboutThePerson(JsonObject row)
    {
        var who = ReadString(row, "subject").Trim().ToLowerInvariant();
        return who.Length == 0 || who is "you" or "me" or "i";
    }

    private static bool QuestionOnly(string text)
    {
        if (!text.EndsWith('?')) return false;
        return !text.Contains('.') && !text.Contains('!');
    }

    private static string StripFence(string json)
    {
        var text = json.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;
        int start = text.IndexOf('\n');
        if (start < 0) return text;
        int end = text.LastIndexOf("```", StringComparison.Ordinal);
        if (end <= start) return text[(start + 1)..].Trim();
        return text[(start + 1)..end].Trim();
    }

    private static string ReadString(JsonObject row, string key)
    {
        if (row[key] is not JsonValue value) return "";
        if (value.TryGetValue<string>(out var text)) return text ?? "";
        return "";
    }

    private static bool ReadPast(JsonObject row)
    {
        if (row["past"] is not JsonValue value) return false;
        if (value.TryGetValue<bool>(out var flag)) return flag;
        if (value.TryGetValue<string>(out var text)) return text.Equals("true", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max].Trim();
}

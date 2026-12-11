using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TalkBuddy.Services;

/// <summary>
/// Word lists (Hugging Face's tokenizer.json) that some text encoders need beside them. The engine knows the
/// usual Qwen word list by heart, but Qwen3.5 has a bigger one, so MOSS-Image's Qwen3.5 9B needs its
/// tokenizer.json handed over with <c>--tokenizer</c>. TalkBuddy finds it by itself (beside the text encoder,
/// then in the text encoders folder) instead of asking the person to choose a file.
/// <para>
/// A word list is recognised by its special words, which come first in the file: Qwen3.5's
/// "&lt;|endoftext|&gt;" is word 248,044 (right after its ordinary words), Qwen2.5's and Qwen3's is 151,643.
/// Checked on OpenMOSS-Team/MOSS-Image-Base's tokenizer/tokenizer.json, 2026-12-10.
/// </para>
/// </summary>
public static class TokenizerFiles
{
    /// <summary>The online helper's id for Qwen3.5's word list (saved as <see cref="Qwen35FileName"/>).</summary>
    public const string Qwen35Id = "qwen35-tokenizer";

    /// <summary>The name the online helper gives it, so it never clashes with another tokenizer.json.</summary>
    public const string Qwen35FileName = "qwen3.5-tokenizer.json";

    /// <summary>The online helper's id for Ling's word list (Ming-Image's text encoder), saved as <see cref="LingFileName"/>.</summary>
    public const string LingId = "ling-tokenizer";

    public const string LingFileName = "ling-tokenizer.json";

    private const int Qwen35EndOfText = 248_044;

    /// <summary>Ling-mini-2.0's "&lt;|endoftext|&gt;" (inclusionAI's Ming-Image tokenizer.json, the same for 0.1 and 0.2, 2026-12-11).</summary>
    private const int LingEndOfText = 156_892;
    private const int QwenEndOfText = 151_643;

    /// <summary>Word lists are small files; anything bigger isn't one.</summary>
    private const long LargestFile = 64L * 1024 * 1024;

    /// <summary>How much of the file is read: the special words come before the ordinary ones.</summary>
    private const int Peek = 2 * 1024 * 1024;

    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, TextFamily Family)> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"Qwen3.5's word list (tokenizer.json)", for the "What it needs" row.</summary>
    public static string Wants(TextNeed? need) => need?.Family switch
    {
        TextFamily.Qwen35 => "Qwen3.5's word list (tokenizer.json)",
        TextFamily.Ling => "Ling's word list (tokenizer.json)",
        _ => "the text encoder's word list (tokenizer.json)",
    };

    public static string? DownloadId(TextNeed? need) => need?.Family switch
    {
        TextFamily.Qwen35 => Qwen35Id,
        TextFamily.Ling => LingId,
        _ => null,
    };

    /// <summary>Which language model's word list a file is: Qwen35, Qwen3 (Qwen2.5 and Qwen3 share one), or Unknown.</summary>
    public static TextFamily FamilyOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > LargestFile) return TextFamily.Unknown;
            if (_cache.TryGetValue(path, out var hit) && hit.Length == info.Length && hit.Written == info.LastWriteTimeUtc)
                return hit.Family;
            var family = Read(path);
            _cache[path] = (info.Length, info.LastWriteTimeUtc, family);
            return family;
        }
        catch { return TextFamily.Unknown; }
    }

    private static TextFamily Read(string path)
    {
        byte[] buf;
        using (var fs = File.OpenRead(path))
        {
            buf = new byte[(int)Math.Min(Peek, fs.Length)];
            int read = 0;
            while (read < buf.Length)
            {
                int r = fs.Read(buf, read, buf.Length - read);
                if (r <= 0) break;
                read += r;
            }
            if (read < buf.Length) Array.Resize(ref buf, read);
        }
        var reader = new Utf8JsonReader(buf, isFinalBlock: false, new JsonReaderState(new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip }));
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return TextFamily.Unknown;
            // Find "added_tokens" at the top level, then the id of <|endoftext|> in it
            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName) continue;
                if (!reader.ValueTextEquals("added_tokens")) { if (!reader.TrySkip()) return TextFamily.Unknown; continue; }
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return TextFamily.Unknown;
                while (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
                {
                    int id = -1;
                    string? content = null;
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        if (reader.ValueTextEquals("id"))
                        {
                            if (!reader.Read()) return TextFamily.Unknown;
                            if (reader.TokenType == JsonTokenType.Number) reader.TryGetInt32(out id);
                        }
                        else if (reader.ValueTextEquals("content"))
                        {
                            if (!reader.Read()) return TextFamily.Unknown;
                            content = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                        }
                        else if (!reader.TrySkip()) return TextFamily.Unknown;   // leaves the reader on the value
                    }
                    if (reader.TokenType != JsonTokenType.EndObject) return TextFamily.Unknown;
                    if (content == "<|endoftext|>")
                        return id switch
                        {
                            Qwen35EndOfText => TextFamily.Qwen35,
                            QwenEndOfText => TextFamily.Qwen3,
                            LingEndOfText => TextFamily.Ling,
                            _ => TextFamily.OtherLlm,
                        };
                }
                return TextFamily.Unknown;
            }
        }
        catch (JsonException) { }
        return TextFamily.Unknown;
    }

    /// <summary>The best word list for <paramref name="need"/> in the folders given (first folder first), or "".</summary>
    public static string FindFor(TextNeed? need, params string?[] folders)
    {
        if (need is null) return "";
        foreach (var folder in folders)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
            try
            {
                var match = Directory.GetFiles(folder, "*.json")
                    .OrderByDescending(p => Path.GetFileName(p).Contains("tokenizer", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(p => FamilyOf(p) == need.Family);
                if (match is not null) return match;
            }
            catch { }
        }
        return "";
    }

    /// <summary>How a file fits as the word list a text encoder needs (the Lightbox's "What it needs" row).</summary>
    public static Fit Check(TextNeed? need, string path, out PartInfo part)
    {
        var family = FamilyOf(path);
        part = family switch
        {
            TextFamily.Qwen35 => new(PartRole.WordList, "Qwen3.5's word list", "Qwen3.5 text encoders (MOSS-Image)"),
            TextFamily.Qwen3 => new(PartRole.WordList, "the Qwen2.5 and Qwen3 word list", "Qwen2.5 and Qwen3 text encoders"),
            TextFamily.Ling => new(PartRole.WordList, "Ling's word list", "Ming-Image's text encoder (Ling-mini-2.0)"),
            TextFamily.OtherLlm => new(PartRole.WordList, "a word list TalkBuddy doesn't know"),
            _ => PartInfo.Unreadable,
        };
        if (family == TextFamily.Unknown || need is null) return Fit.Unsure;
        return family == need.Family ? Fit.Right : Fit.Wrong;
    }
}

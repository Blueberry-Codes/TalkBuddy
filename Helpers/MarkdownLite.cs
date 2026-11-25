using System;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace TalkBuddy.Helpers;

/// <summary>
/// Just enough Markdown for chat replies, drawn as text runs (no HTML, no web view): **bold**,
/// *italic*, `code`, headings, bullet and numbered lists, quotes, rules and fenced code blocks.
/// Models write this constantly; showing the asterisks made replies look unfinished.
/// Replies without any Markdown keep the plain fast path. The raw text is untouched, so Copy
/// and "Remember this" still get exactly what the model wrote.
/// </summary>
public static class MarkdownLite
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Courier New, monospace");

    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^(\s*)[-*+]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"^(\s*)(\d+)[.)]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Rule = new(@"^\s*([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex Quote = new(@"^\s*>\s?(.*)$", RegexOptions.Compiled);
    private static readonly Regex InlineRx = new(
        @"(\*\*(?<b>[^*\n]+?)\*\*)|(__(?<b2>[^_\n]+?)__)|(`(?<c>[^`\n]+)`)|((?<![\w*])\*(?<i>[^*\s][^*\n]*?)\*(?![\w*]))|((?<![\w_])_(?<i2>[^_\s][^_\n]*?)_(?![\w_]))",
        RegexOptions.Compiled);

    private static bool LooksLikeMarkdown(string text) =>
        text.Contains("**") || text.Contains('`') || text.Contains("__")
        || Regex.IsMatch(text, @"(^|\n)\s*([-*+]\s|#{1,6}\s|>\s|\d+[.)]\s)")
        || Regex.IsMatch(text, @"(^|\n)\s*([-*_])(\s*\2){2,}\s*(\n|$)")   // a divider line on its own
        || Regex.IsMatch(text, @"(?<![\w*])\*[^*\s][^*\n]*\*(?![\w*])");

    public static void Render(SelectableTextBlock tb, string? text)
    {
        text ??= "";
        if (text.Length == 0 || text.Length > 60_000 || !LooksLikeMarkdown(text))
        {
            tb.Inlines = null;
            tb.Text = text;
            return;
        }

        var inlines = new InlineCollection();
        bool first = true, inCode = false;
        double size = tb.FontSize;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw;
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;   // the fence line itself isn't shown
                continue;
            }
            if (!first) inlines.Add(new LineBreak());
            first = false;

            if (inCode)
            {
                inlines.Add(new Run(line.Length == 0 ? " " : line) { FontFamily = Mono, FontSize = size * 0.86, FontWeight = FontWeight.Normal });
                continue;
            }
            Match m;
            if ((m = Heading.Match(line)).Success)
            {
                double k = m.Groups[1].Length switch { 1 => 1.32, 2 => 1.18, _ => 1.06 };
                AddInline(inlines, m.Groups[2].Value, size * k, FontWeight.SemiBold);
            }
            else if (Rule.IsMatch(line))
            {
                inlines.Add(new Run("·   ·   ·") { FontSize = size * 0.9 });
            }
            else if ((m = Bullet.Match(line)).Success)
            {
                inlines.Add(new Run(Indent(m.Groups[1].Value) + "•  "));
                AddInline(inlines, m.Groups[2].Value, size, null);
            }
            else if ((m = Numbered.Match(line)).Success)
            {
                inlines.Add(new Run(Indent(m.Groups[1].Value) + m.Groups[2].Value + ".  "));
                AddInline(inlines, m.Groups[3].Value, size, null);
            }
            else if ((m = Quote.Match(line)).Success)
            {
                inlines.Add(new Run("│  ") { FontWeight = FontWeight.Light });
                var before = inlines.Count;
                AddInline(inlines, m.Groups[1].Value, size, null);
                for (int i = before; i < inlines.Count; i++) if (inlines[i] is Run r) r.FontStyle = FontStyle.Italic;
            }
            else
            {
                AddInline(inlines, line, size, null);
            }
        }
        tb.Text = null;
        tb.Inlines = inlines;
    }

    private static string Indent(string leading) => new(' ', Math.Min(12, leading.Replace("\t", "    ").Length / 2 * 3));

    private static void AddInline(InlineCollection inlines, string text, double size, FontWeight? weight)
    {
        int pos = 0;
        foreach (Match m in InlineRx.Matches(text))
        {
            if (m.Index > pos) inlines.Add(Plain(text[pos..m.Index], size, weight));
            if (m.Groups["b"].Success || m.Groups["b2"].Success)
                inlines.Add(Sized(new Run(m.Groups["b"].Success ? m.Groups["b"].Value : m.Groups["b2"].Value)
                    { FontWeight = FontWeight.SemiBold }, size, weight is null));
            else if (m.Groups["c"].Success)
                inlines.Add(new Run(m.Groups["c"].Value) { FontFamily = Mono, FontSize = size * 0.88, FontWeight = FontWeight.Normal });
            else
            {
                var r = new Run(m.Groups["i"].Success ? m.Groups["i"].Value : m.Groups["i2"].Value) { FontStyle = FontStyle.Italic };
                if (weight is { } w) r.FontWeight = w;
                inlines.Add(Sized(r, size, weight is null));
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) inlines.Add(Plain(text[pos..], size, weight));
    }

    // Ordinary text inherits the reply's font size and weight (so a later font-size change still
    // applies); only headings carry their own size.
    private static Run Plain(string s, double size, FontWeight? weight)
    {
        var r = new Run(s);
        if (weight is { } w) { r.FontWeight = w; r.FontSize = size; }
        return r;
    }

    private static Run Sized(Run r, double size, bool inherit)
    {
        if (!inherit) r.FontSize = size;
        return r;
    }
}

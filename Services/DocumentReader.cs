using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace TalkBuddy.Services;

public sealed record DocumentText(string Text, bool IsTruncated, long FileSizeBytes);

/// <summary>Local, bounded text extraction shared by attachments and read_document.</summary>
public static class DocumentReader
{
    public const long MaxFileBytes = 20 * 1024 * 1024;
    public static readonly string[] SupportedExtensions = [".pdf", ".docx", ".txt", ".md", ".csv", ".json", ".log", ".xml", ".yaml", ".yml"];

    public static bool Supports(string path) => SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static DocumentText Read(string path, int maxChars, CancellationToken ct = default)
    {
        if (maxChars < 1) throw new ArgumentOutOfRangeException(nameof(maxChars));
        ct.ThrowIfCancellationRequested();
        if (!Supports(path))
            throw new ArgumentException("Choose a PDF, Word (.docx), or plain text document. Older .doc files must be saved as .docx first.");
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("This document could not be found. Choose it again.");
        if (info.Length > MaxFileBytes)
            throw new InvalidOperationException("This document is larger than 20 MB. Try a smaller document or save a shorter section.");

        string text;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            text = extension switch
            {
                ".pdf" => ReadPdf(path, maxChars + 1, ct),
                ".docx" => ReadDocx(path, maxChars + 1, ct),
                _ => ReadPlainText(path, maxChars + 1, ct),
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not UnauthorizedAccessException && ex is not FileNotFoundException)
        {
            throw new InvalidOperationException("Couldn't read this document. It may be damaged, password-protected, or too complex to extract. " + ex.Message, ex);
        }
        ct.ThrowIfCancellationRequested();
        if (text.Contains('\0'))
        {
            // In a plain-text file a NUL means it's really binary. PDF and Word extractors, though,
            // emit NUL for glyphs with no Unicode mapping (common with embedded fonts): drop those
            // characters instead of rejecting an otherwise readable document.
            if (extension is not (".pdf" or ".docx"))
                throw new InvalidOperationException("This looks like a binary file, not a plain text document.");
            text = text.Replace("\0", "");
        }
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("No readable text was found. Scanned PDFs need text recognition (OCR) before they can be attached.");
        bool truncated = text.Length > maxChars;
        int length = Math.Min(text.Length, maxChars);
        if (truncated && length > 0 && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length])) length--;
        return new DocumentText(text[..length], truncated, info.Length);
    }

    private static string ReadPlainText(string path, int limit, CancellationToken ct)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[limit];
        int length = 0;
        while (length < limit)
        {
            ct.ThrowIfCancellationRequested();
            int count = reader.Read(buffer, length, limit - length);
            if (count == 0) break;
            length += count;
        }
        return new string(buffer, 0, length);
    }

    private static string ReadPdf(string path, int limit, CancellationToken ct)
    {
        var text = new StringBuilder();
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(path);
        foreach (var page in pdf.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            var pageText = ContentOrderTextExtractor.GetText(page);
            if (string.IsNullOrWhiteSpace(pageText)) continue;
            AppendBounded(text, $"[Page {page.Number}]\n{pageText}\n\n", limit);
            if (text.Length >= limit) break;
        }
        return text.ToString();
    }

    private static string ReadDocx(string path, int limit, CancellationToken ct)
    {
        var text = new StringBuilder();
        using var document = WordprocessingDocument.Open(path, false, new OpenSettings { MaxCharactersInPart = 4_000_000 });
        var body = document.MainDocumentPart?.Document?.Body;
        if (body is null) return "";
        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            ct.ThrowIfCancellationRequested();
            AppendBounded(text, paragraph.InnerText + "\n", limit);
            if (text.Length >= limit) break;
        }
        return text.ToString();
    }

    private static void AppendBounded(StringBuilder text, string part, int limit) =>
        text.Append(part.AsSpan(0, Math.Min(part.Length, limit - text.Length)));
}

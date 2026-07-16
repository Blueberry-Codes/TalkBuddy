using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

public class ToolExecutor
{
    private readonly AppSettings _settings;

    public static IReadOnlyList<ToolDefinition> AllTools { get; } = BuildToolList();

    public ToolExecutor(AppSettings settings) => _settings = settings;

    /// <summary>
    /// Executes a tool call. <paramref name="maxTier"/> gates which tools may run — a defense-in-depth
    /// check in case a model calls a tool outside the tier it was actually told about (e.g. a
    /// misbehaving server not enforcing the advertised tool list). Defaults to Full for callers
    /// that don't do tiering.
    /// </summary>
    public string Execute(string toolName, string argumentsJson, int maxTier = ToolTiering.Full)
    {
        if (!ToolTiering.IsAllowed(toolName, maxTier))
            return ToolTiering.BlockedMessage(toolName, maxTier);

        try
        {
            using var doc  = JsonDocument.Parse(argumentsJson);
            var       root = doc.RootElement;

            return toolName switch
            {
                "read_file"        => ReadFile(root),
                "write_file"       => WriteFile(root),
                "append_file"      => AppendFile(root),
                "edit_file"        => EditFile(root),
                "list_directory"   => ListDirectory(root),
                "create_directory" => CreateDirectory(root),
                "move_file"        => MoveFile(root),
                "rename_file"      => RenameFile(root),
                "copy_file"        => CopyFile(root),
                "delete_file"      => DeleteFile(root),
                "get_file_info"    => GetFileInfo(root),
                "search"           => Search(root),
                "read_document"    => ReadDocument(root),
                "calculate"        => Calculate(root),
                "save_note"        => SaveNote(root),
                "read_notes"       => ReadNotes(root),
                "get_datetime"     => GetDatetime(root),
                "open_file"        => OpenFile(root),
                _                  => $"Unknown tool: {toolName}"
            };
        }
        catch (UnauthorizedAccessException ex) { return $"Access denied: {ex.Message}"; }
        catch (ArgumentException ex)           { return $"Bad argument: {ex.Message}"; }
        catch (Exception ex)                   { return $"Error: {ex.Message}"; }
    }

    // ── Tool implementations ──────────────────────────────────────────────────

    private string ReadFile(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        var content  = File.ReadAllText(full);
        int offset   = Math.Clamp(OptionalInt(args, "offset", 0), 0, content.Length);
        int maxChars = Math.Clamp(OptionalInt(args, "max_chars", 32_000), 1, 32_000);

        if (offset == 0 && content.Length <= maxChars) return content;

        var slice = content.Substring(offset, Math.Min(maxChars, content.Length - offset));
        var end   = offset + slice.Length;
        var note  = end < content.Length
            ? $"\n\n[Showing chars {offset:N0}–{end:N0} of {content.Length:N0} — call read_file again with offset={end} for more]"
            : $"\n\n[Showing chars {offset:N0}–{end:N0} of {content.Length:N0} — end of file]";
        return slice + note;
    }

    private string EditFile(JsonElement args)
    {
        var path    = RequireString(args, "path");
        var find    = RequireString(args, "find");
        var replace = RequireString(args, "replace");
        if (find.Length == 0) throw new ArgumentException("\"find\" must not be empty.");

        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        var content = File.ReadAllText(full);
        int count = 0, idx = 0;
        while ((idx = content.IndexOf(find, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += find.Length;
        }
        if (count == 0)
            return $"Text not found in {path} — nothing changed. Check the exact wording (search is case-sensitive).";

        File.WriteAllText(full, content.Replace(find, replace, StringComparison.Ordinal));
        return $"Replaced {count} occurrence{(count == 1 ? "" : "s")} in {path}.";
    }

    private string WriteFile(JsonElement args)
    {
        var path    = RequireString(args, "path");
        var content = RequireString(args, "content");
        var full    = WorkspaceGuard.Validate(path, _settings);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return $"Written: {path} ({content.Length:N0} chars)";
    }

    private string AppendFile(JsonElement args)
    {
        var path    = RequireString(args, "path");
        var content = RequireString(args, "content");
        var full    = WorkspaceGuard.Validate(path, _settings);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.AppendAllText(full, content);
        return $"Appended {content.Length:N0} chars to: {path}";
    }

    private string ListDirectory(JsonElement args)
    {
        var relPath = args.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? "."
            : ".";

        var full = WorkspaceGuard.Validate(relPath, _settings);
        if (!Directory.Exists(full)) return $"Directory not found: {relPath}";

        var sb = new StringBuilder();
        sb.AppendLine($"Contents of: {relPath}");
        foreach (var dir in Directory.GetDirectories(full).OrderBy(d => d))
            sb.AppendLine($"  📁 {Path.GetFileName(dir)}/");
        foreach (var file in Directory.GetFiles(full).OrderBy(f => f))
        {
            var info = new FileInfo(file);
            sb.AppendLine($"  📄 {info.Name}  ({FormatBytes(info.Length)})");
        }
        return sb.ToString().TrimEnd();
    }

    private string CreateDirectory(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        Directory.CreateDirectory(full);
        return $"Directory created: {path}";
    }

    private string MoveFile(JsonElement args)
    {
        var src     = RequireString(args, "src");
        var dst     = RequireString(args, "dst");
        var fullSrc = WorkspaceGuard.Validate(src, _settings);
        var fullDst = WorkspaceGuard.Validate(dst, _settings);
        if (!File.Exists(fullSrc)) return $"Source file not found: {src}";
        Directory.CreateDirectory(Path.GetDirectoryName(fullDst)!);
        File.Move(fullSrc, fullDst, overwrite: false);
        return $"Moved: {src} → {dst}";
    }

    private static string GetDatetime(JsonElement _)
    {
        var now = DateTime.Now;
        return $"{now:dddd, MMMM d, yyyy}  {now:h:mm tt}";
    }

    private string Search(JsonElement args)
    {
        var query   = RequireString(args, "query");
        var relPath = args.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? "."
            : ".";

        var workspace = Path.GetFullPath(_settings.WorkspaceFolder
            ?? throw new InvalidOperationException("No workspace folder configured."));
        var baseDir = WorkspaceGuard.Validate(relPath, _settings);
        if (!Directory.Exists(baseDir)) return $"Directory not found: {relPath}";

        var results = new List<string>();

        foreach (var file in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
        {
            if (results.Count >= 100) break;

            var rel = Path.GetRelativePath(workspace, file);

            if (Path.GetFileName(file).Contains(query, StringComparison.OrdinalIgnoreCase))
                results.Add($"📄 {rel}  (filename match)");

            // Content scan only for reasonably-sized text files — reading a multi-GB
            // binary (video, model weights) here would hang the app or exhaust memory.
            var info = new FileInfo(file);
            if (info.Length > MaxSearchFileBytes || _unsearchableExtensions.Contains(info.Extension))
                continue;

            try
            {
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length && results.Count < 100; i++)
                {
                    if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                        results.Add($"📄 {rel}:{i + 1}: {lines[i].Trim()}");
                }
            }
            catch { /* binary or locked — skip */ }
        }

        if (results.Count == 0) return $"No results found for \"{query}\".";

        var sb    = new StringBuilder();
        var shown = Math.Min(results.Count, 50);
        sb.AppendLine($"Search results for \"{query}\":");
        sb.AppendLine();
        foreach (var r in results.Take(shown))
            sb.AppendLine(r);
        if (results.Count > 50)
            sb.AppendLine($"\n[...showing {shown} of {results.Count} matches — narrow your query]");
        return sb.ToString().TrimEnd();
    }

    // UseShellExecute *runs* these rather than viewing them — a model (or a prompt-injected
    // document fed through read_document) could write_file a script and then open_file it.
    // The confirm dialog alone isn't enough protection for a non-technical audience.
    private static readonly HashSet<string> _shellExecuteBlocked = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".com", ".scr", ".pif", ".msi", ".msp", ".msc",
        ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta",
        ".cpl", ".jar", ".lnk", ".url", ".reg", ".inf", ".application", ".appref-ms",
        ".gadget", ".sh", ".py",
    };

    private string OpenFile(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        var ext = Path.GetExtension(full);
        if (_shellExecuteBlocked.Contains(ext))
            return $"Can't open '{ext}' files — this file type runs as a program instead of " +
                   "opening for viewing, so open_file refuses it for safety.";

        Process.Start(new ProcessStartInfo { FileName = full, UseShellExecute = true });
        return $"Opened: {path}";
    }

    private string CopyFile(JsonElement args)
    {
        var src     = RequireString(args, "src");
        var dst     = RequireString(args, "dst");
        var fullSrc = WorkspaceGuard.Validate(src, _settings);
        var fullDst = WorkspaceGuard.Validate(dst, _settings);
        if (!File.Exists(fullSrc)) return $"Source file not found: {src}";
        if (File.Exists(fullDst)) return $"Destination already exists: {dst}";
        Directory.CreateDirectory(Path.GetDirectoryName(fullDst)!);
        File.Copy(fullSrc, fullDst);
        return $"Copied: {src} → {dst}";
    }

    private string DeleteFile(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        if (OperatingSystem.IsWindows())
        {
            return RecycleBin.TryDelete(full)
                ? $"Sent to Recycle Bin: {path} (recoverable from the Recycle Bin)"
                : $"Could not delete: {path} — the file may be open in another program.";
        }
        File.Delete(full);
        return $"Deleted permanently (no Recycle Bin on this OS): {path}";
    }

    private static string Calculate(JsonElement args)
    {
        var expr   = RequireString(args, "expression");
        var result = SafeCalculator.Evaluate(expr);
        return $"{expr} = {result.ToString("0.##########", CultureInfo.InvariantCulture)}";
    }

    // ── Persistent notes (fixed app-owned file — not workspace-relative) ──────

    private const int MaxNotesChars = 8_000;

    private static string NotesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "Notes.md");

    private static string SaveNote(JsonElement args)
    {
        var note = RequireString(args, "note").Trim().Replace('\n', ' ').Replace("\r", "");
        if (note.Length == 0) throw new ArgumentException("\"note\" must not be empty.");
        if (note.Length > 500) note = note[..500];

        var line        = $"- [{DateTime.Now:yyyy-MM-dd}] {note}{Environment.NewLine}";
        var existingLen = File.Exists(NotesPath) ? new FileInfo(NotesPath).Length : 0;
        if (existingLen + line.Length > MaxNotesChars)
            return "The notes file is full. Tell the user their saved notes are full — " +
                   @"old ones can be trimmed by opening %AppData%\TalkBuddy\Notes.md in any text editor.";

        Directory.CreateDirectory(Path.GetDirectoryName(NotesPath)!);
        File.AppendAllText(NotesPath, line);
        return $"Noted: {note}";
    }

    private static string ReadNotes(JsonElement _)
    {
        if (!File.Exists(NotesPath)) return "No notes saved yet.";
        var content = File.ReadAllText(NotesPath).Trim();
        return content.Length == 0 ? "No notes saved yet." : content;
    }

    // ── Document text extraction ──────────────────────────────────────────────

    private string ReadDocument(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (ext is not (".pdf" or ".docx"))
            return "read_document supports .pdf and .docx files — use read_file for plain text files.";

        string text;
        try
        {
            text = ext == ".pdf" ? ExtractPdfText(full) : ExtractDocxText(full);
        }
        catch (Exception ex)
        {
            return $"Couldn't read this document — it may be password-protected or corrupted. ({ex.Message})";
        }

        text = text.Trim();
        if (text.Length == 0)
            return "No readable text found — if this is a scanned PDF (images of pages), the text can't be extracted.";
        return text.Length > 32_000
            ? text[..32_000] + $"\n\n[...truncated — {text.Length:N0} chars total]"
            : text;
    }

    private static string ExtractPdfText(string full)
    {
        var sb = new StringBuilder();
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(full);
        foreach (var page in pdf.GetPages())
        {
            sb.AppendLine($"— Page {page.Number} —");
            sb.AppendLine(UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor
                .ContentOrderTextExtractor.GetText(page));
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string ExtractDocxText(string full)
    {
        var sb = new StringBuilder();
        using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(full, isEditable: false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return "";
        foreach (var para in body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>())
            sb.AppendLine(para.InnerText);
        return sb.ToString();
    }

    private string GetFileInfo(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";
        var fi   = new FileInfo(full);
        var size = fi.Length switch
        {
            >= 1_073_741_824 => $"{fi.Length / 1_073_741_824.0:F1} GB",
            >= 1_048_576     => $"{fi.Length / 1_048_576.0:F1} MB",
            >= 1_024         => $"{fi.Length / 1_024.0:F1} KB",
            _                => $"{fi.Length} bytes"
        };
        return $"Name: {fi.Name}\nSize: {size}\nExtension: {fi.Extension}\nCreated: {fi.CreationTime:yyyy-MM-dd HH:mm}\nModified: {fi.LastWriteTime:yyyy-MM-dd HH:mm}";
    }

    private string RenameFile(JsonElement args)
    {
        var path    = RequireString(args, "path");
        var newName = RequireString(args, "new_name");

        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || newName.Contains('/') || newName.Contains('\\'))
            throw new ArgumentException("new_name must be a filename only, not a path.");

        var fullSrc = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(fullSrc)) return $"File not found: {path}";

        var fullDst = Path.Combine(Path.GetDirectoryName(fullSrc)!, newName);
        File.Move(fullSrc, fullDst, overwrite: false);
        return $"Renamed: {Path.GetFileName(path)} → {newName}";
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private const long MaxSearchFileBytes = 2_000_000;

    private static readonly HashSet<string> _unsearchableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".so", ".zip", ".7z", ".rar", ".gz", ".tar", ".iso",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico",
        ".mp3", ".wav", ".flac", ".mp4", ".avi", ".mkv", ".mov", ".wmv",
        ".pdf", ".gguf", ".safetensors", ".ckpt", ".bin", ".pt", ".onnx",
    };

    private static string RequireString(JsonElement args, string key)
    {
        if (!args.TryGetProperty(key, out var val) || val.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"Missing required argument: \"{key}\"");
        return val.GetString()!;
    }

    private static int OptionalInt(JsonElement args, string key, int fallback)
        => args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
           && v.TryGetInt32(out var n) ? n : fallback;

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_048_576 => $"{bytes / 1_048_576.0:F1} MB",
        >= 1_024     => $"{bytes / 1_024.0:F0} KB",
        _            => $"{bytes} B"
    };

    // ── Tool schema ───────────────────────────────────────────────────────────

    private static IReadOnlyList<ToolDefinition> BuildToolList()
    {
        static JsonObject Params(params (string name, string type, string desc, bool req)[] fields)
        {
            var props = new JsonObject();
            var reqs  = new JsonArray();
            foreach (var (name, type, desc, required) in fields)
            {
                props[name] = new JsonObject { ["type"] = type, ["description"] = desc };
                if (required) reqs.Add(name);
            }
            return new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = reqs };
        }

        return
        [
            // ── Tier 1 (Basic) — the core ~8 tools every model gets ──────────
            new ToolDefinition(
                "read_file",
                "Read the contents of a file in the workspace. Long files are returned in chunks — use offset to continue reading.",
                Params(
                    ("path",      "string", "Relative path to the file within the workspace.",       true),
                    ("offset",    "number", "Character position to start reading from (default 0).", false),
                    ("max_chars", "number", "Maximum characters to return (default and cap 32000).", false)),
                Tier: 1),

            new ToolDefinition(
                "write_file",
                "Write content to a file, creating or overwriting it.",
                Params(
                    ("path",    "string", "Relative file path within the workspace.", true),
                    ("content", "string", "Full content to write.",                   true)),
                Tier: 1),

            new ToolDefinition(
                "list_directory",
                "List files and subdirectories inside a workspace directory.",
                Params(("path", "string", "Relative directory path. Use \".\" for the workspace root.", false)),
                Tier: 1),

            new ToolDefinition(
                "search",
                "Search for a text query across all filenames and file contents in the workspace. Returns matching filenames and matching lines with line numbers.",
                Params(
                    ("query", "string", "Text to search for (case-insensitive).",                              true),
                    ("path",  "string", "Subdirectory to search within. Use \".\" for the workspace root.", false)),
                Tier: 1),

            new ToolDefinition(
                "calculate",
                "Do arithmetic exactly. Supports + - * / % ^ and parentheses, e.g. \"(90 / 3) * 1.5\". Always use this for math instead of computing in your head.",
                Params(("expression", "string", "The arithmetic expression to evaluate.", true)),
                Tier: 1),

            new ToolDefinition(
                "save_note",
                "Save a short note to permanent memory. Notes persist across ALL conversations — use this when the user asks you to remember something.",
                Params(("note", "string", "The fact to remember, as one short sentence.", true)),
                Tier: 1),

            new ToolDefinition(
                "read_notes",
                "Read back all previously saved notes. Use this when the user asks about something they told you to remember.",
                new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray() },
                Tier: 1),

            new ToolDefinition(
                "get_datetime",
                "Get the current local date and time.",
                new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray() },
                Tier: 1),

            // ── Tier 2 (Standard) — more file/document editing ───────────────
            new ToolDefinition(
                "append_file",
                "Append content to the end of a file, creating it if it does not exist.",
                Params(
                    ("path",    "string", "Relative file path within the workspace.", true),
                    ("content", "string", "Content to append.",                       true)),
                Tier: 2),

            new ToolDefinition(
                "edit_file",
                "Find and replace text in a file. Replaces every occurrence of 'find' with 'replace'. Use this for small edits instead of rewriting the whole file with write_file.",
                Params(
                    ("path",    "string", "Relative file path within the workspace.", true),
                    ("find",    "string", "Exact text to find (case-sensitive).",     true),
                    ("replace", "string", "Text to replace it with.",                 true)),
                Tier: 2),

            new ToolDefinition(
                "create_directory",
                "Create a new directory inside the workspace.",
                Params(("path", "string", "Relative path of the new directory.", true)),
                Tier: 2),

            new ToolDefinition(
                "get_file_info",
                "Get metadata about a file: name, size, extension, creation date, and last modified date.",
                Params(("path", "string", "Relative path to the file within the workspace.", true)),
                Tier: 2),

            new ToolDefinition(
                "read_document",
                "Extract the text from a PDF (.pdf) or Word (.docx) document in the workspace so you can read or summarize it. Use read_file for plain text files.",
                Params(("path", "string", "Relative path to the .pdf or .docx file.", true)),
                Tier: 2),

            // ── Tier 3 (Full) — structural file management + launching apps ──
            new ToolDefinition(
                "move_file",
                "Move a file to a different directory within the workspace.",
                Params(
                    ("src", "string", "Current relative path of the file.", true),
                    ("dst", "string", "New relative path for the file.",     true)),
                Tier: 3),

            new ToolDefinition(
                "rename_file",
                "Rename a file in place without moving it to a different directory.",
                Params(
                    ("path",     "string", "Relative path to the file.",              true),
                    ("new_name", "string", "New filename only (no path separators).", true)),
                Tier: 3),

            new ToolDefinition(
                "copy_file",
                "Copy a file to a new location within the workspace. The destination must not already exist.",
                Params(
                    ("src", "string", "Relative path of the source file.", true),
                    ("dst", "string", "Relative path for the copy.",       true)),
                Tier: 3),

            new ToolDefinition(
                "delete_file",
                "Send a file to the Recycle Bin (recoverable, not permanent). Always requires user confirmation.",
                Params(("path", "string", "Relative path to the file within the workspace.", true)),
                Tier: 3),

            new ToolDefinition(
                "open_file",
                "Open a file in the workspace using the user's default application (e.g. opens .txt in Notepad, .pdf in a PDF viewer). Always requires user confirmation before opening.",
                Params(("path", "string", "Relative path to the file within the workspace.", true)),
                Tier: 3),
        ];
    }
}

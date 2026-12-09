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
    private readonly NotesStore _notes;

    public static IReadOnlyList<ToolDefinition> AllTools { get; } = BuildToolList();

    public ToolExecutor(AppSettings settings, NotesStore? notes = null)
    {
        _settings = settings;
        _notes = notes ?? new NotesStore();
    }

    /// <summary>
    /// Executes a tool call. <paramref name="maxTier"/> gates which tools may run: a defense-in-depth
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
        if (TooBigToRead(full) is { } tooBig) return tooBig;

        var content  = File.ReadAllText(full);
        int offset   = Math.Clamp(OptionalInt(args, "offset", 0), 0, content.Length);
        int maxChars = Math.Clamp(OptionalInt(args, "max_chars", 32_000), 1, 32_000);

        if (offset == 0 && content.Length <= maxChars) return content;

        var slice = content.Substring(offset, Math.Min(maxChars, content.Length - offset));
        var end   = offset + slice.Length;
        var note  = end < content.Length
            ? $"\n\n[Showing chars {offset:N0}–{end:N0} of {content.Length:N0}; call read_file again with offset={end} for more]"
            : $"\n\n[Showing chars {offset:N0}–{end:N0} of {content.Length:N0}, end of file]";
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
        if (TooBigToRead(full) is { } tooBig) return tooBig;

        var content = File.ReadAllText(full);
        int count = 0, idx = 0;
        while ((idx = content.IndexOf(find, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += find.Length;
        }
        if (count == 0)
            return $"Text not found in {path}, nothing changed. Check the exact wording (search is case-sensitive).";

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

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible    = true,
            AttributesToSkip      = FileAttributes.ReparsePoint | FileAttributes.System,
        };

        foreach (var file in Directory.EnumerateFiles(baseDir, "*", enumOptions))
        {
            if (results.Count >= 100) break;

            var rel = Path.GetRelativePath(workspace, file);

            if (Path.GetFileName(file).Contains(query, StringComparison.OrdinalIgnoreCase))
                results.Add($"📄 {rel}  (filename match)");

            // Content scan only for reasonably-sized text files: reading a multi-GB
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
            catch { /* binary or locked: skip */ }
        }

        if (results.Count == 0) return $"No results found for \"{query}\".";

        var sb    = new StringBuilder();
        var shown = Math.Min(results.Count, 50);
        sb.AppendLine($"Search results for \"{query}\":");
        sb.AppendLine();
        foreach (var r in results.Take(shown))
            sb.AppendLine(r);
        if (results.Count > 50)
            sb.AppendLine($"\n[...showing {shown} of {results.Count} matches; narrow your query]");
        return sb.ToString().TrimEnd();
    }

    // UseShellExecute hands the file to whatever Windows has for it, and for many types that *runs* it
    // (scripts, installers, shortcuts, macro documents, web pages with script). A model, or a document it
    // read that tells it what to do, could write a file and then ask to open it, and the confirm dialog
    // alone isn't enough for someone new to computers. So open_file opens only types that show something:
    // text, PDFs, pictures, sound, video, and documents without macros. Anything else is refused.
    internal static readonly HashSet<string> OpenableTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".log", ".json", ".yaml", ".yml", ".toml", ".ini",
        ".pdf",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".avif", ".ico",
        ".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac", ".opus", ".wma",
        ".mp4", ".webm", ".avi", ".mkv", ".mov", ".m4v", ".wmv",
        ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".epub",
    };

    private string OpenFile(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        var ext = Path.GetExtension(full);
        if (!OpenableTypes.Contains(ext))
            return ext.Length == 0
                ? "Can't open a file without a type (like .txt or .pdf): open_file only opens files for viewing."
                : $"Can't open '{ext}' files: open_file only opens files for viewing (text, PDFs, pictures, sound, video, " +
                  "documents without macros), because other types can run as programs.";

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
                : $"Could not delete {path}. The file was not deleted (it may be open in another program, or could not be moved to the Recycle Bin and the permanent delete was declined).";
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

    // ── Persistent notes (fixed app-owned file: not workspace-relative) ──────

    private string SaveNote(JsonElement args)
    {
        var note = NotesStore.NormalizeText(RequireString(args, "note"));
        if (note.Length == 0) throw new ArgumentException("\"note\" must not be empty.");
        if (note.Length > NotesStore.MaxAgentNoteChars)
        {
            int length = NotesStore.MaxAgentNoteChars;
            if (char.IsHighSurrogate(note[length - 1]) && char.IsLowSurrogate(note[length])) length--;
            note = note[..length];
        }
        _notes.Add(note);
        return $"Noted: {note}";
    }

    private string ReadNotes(JsonElement _) => _notes.ReadForModel();

    // ── Document text extraction ──────────────────────────────────────────────

    private string ReadDocument(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";

        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (ext is not (".pdf" or ".docx"))
            return "read_document supports .pdf and .docx files; use read_file for plain text files.";

        try
        {
            var document = DocumentReader.Read(full, 32_000);
            return document.Text.Trim() + (document.IsTruncated
                ? "\n\n[First 32,000 characters shown. Ask about a shorter document for more detail.]" : "");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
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

    /// <summary>Text files bigger than this aren't read or edited whole (a video or database would load gigabytes).</summary>
    private const long MaxReadFileBytes = 20_000_000;

    private static string? TooBigToRead(string full)
    {
        var size = new FileInfo(full).Length;
        return size > MaxReadFileBytes
            ? $"That file is {size / 1_000_000:N0} MB, too big to read or change here (the limit is {MaxReadFileBytes / 1_000_000} MB). It may not be a text file."
            : null;
    }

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
            // ── Tier 1 (Basic): the core ~8 tools every model gets ──────────
            new ToolDefinition(
                "read_file",
                "Read the contents of a file in the workspace. Long files are returned in chunks; use offset to continue reading.",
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
                "Save a short note to permanent memory. Notes persist across ALL conversations; use this when the user asks you to remember something.",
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

            // ── Tier 2 (Standard): more file/document editing ───────────────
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

            // ── Tier 3 (Full): structural file management + launching apps ──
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
                "Open a file in the workspace for the user to look at, in their default application (e.g. .txt in Notepad, .pdf in a PDF viewer). Only viewing types: text, PDFs, pictures, sound, video, and .docx/.xlsx/.pptx documents. Always requires user confirmation before opening.",
                Params(("path", "string", "Relative path to the file within the workspace.", true)),
                Tier: 3),
        ];
    }
}

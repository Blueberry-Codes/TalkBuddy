using System.Diagnostics;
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

    public string Execute(string toolName, string argumentsJson)
    {
        try
        {
            using var doc  = JsonDocument.Parse(argumentsJson);
            var       root = doc.RootElement;

            return toolName switch
            {
                "read_file"        => ReadFile(root),
                "write_file"       => WriteFile(root),
                "append_file"      => AppendFile(root),
                "list_directory"   => ListDirectory(root),
                "create_directory" => CreateDirectory(root),
                "move_file"        => MoveFile(root),
                "rename_file"      => RenameFile(root),
                "copy_file"        => CopyFile(root),
                "get_file_info"    => GetFileInfo(root),
                "search"           => Search(root),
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

        var content = File.ReadAllText(full);
        return content.Length > 32_000
            ? content[..32_000] + $"\n\n[...truncated — {content.Length:N0} chars total]"
            : content;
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

        var results    = new List<string>();
        var queryLower = query.ToLowerInvariant();

        foreach (var file in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
        {
            if (results.Count >= 100) break;

            var rel = Path.GetRelativePath(workspace, file);

            if (Path.GetFileName(file).Contains(queryLower, StringComparison.OrdinalIgnoreCase))
                results.Add($"📄 {rel}  (filename match)");

            try
            {
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length && results.Count < 100; i++)
                {
                    if (lines[i].Contains(queryLower, StringComparison.OrdinalIgnoreCase))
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

    private string OpenFile(JsonElement args)
    {
        var path = RequireString(args, "path");
        var full = WorkspaceGuard.Validate(path, _settings);
        if (!File.Exists(full)) return $"File not found: {path}";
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

    private static string RequireString(JsonElement args, string key)
    {
        if (!args.TryGetProperty(key, out var val) || val.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"Missing required argument: \"{key}\"");
        return val.GetString()!;
    }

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
            new ToolDefinition(
                "read_file",
                "Read the full contents of a file in the workspace.",
                Params(("path", "string", "Relative path to the file within the workspace.", true))),

            new ToolDefinition(
                "write_file",
                "Write content to a file, creating or overwriting it.",
                Params(
                    ("path",    "string", "Relative file path within the workspace.", true),
                    ("content", "string", "Full content to write.",                   true))),

            new ToolDefinition(
                "append_file",
                "Append content to the end of a file, creating it if it does not exist.",
                Params(
                    ("path",    "string", "Relative file path within the workspace.", true),
                    ("content", "string", "Content to append.",                       true))),

            new ToolDefinition(
                "list_directory",
                "List files and subdirectories inside a workspace directory.",
                Params(("path", "string", "Relative directory path. Use \".\" for the workspace root.", false))),

            new ToolDefinition(
                "create_directory",
                "Create a new directory inside the workspace.",
                Params(("path", "string", "Relative path of the new directory.", true))),

            new ToolDefinition(
                "move_file",
                "Move a file to a different directory within the workspace.",
                Params(
                    ("src", "string", "Current relative path of the file.", true),
                    ("dst", "string", "New relative path for the file.",     true))),

            new ToolDefinition(
                "rename_file",
                "Rename a file in place without moving it to a different directory.",
                Params(
                    ("path",     "string", "Relative path to the file.",              true),
                    ("new_name", "string", "New filename only (no path separators).", true))),

            new ToolDefinition(
                "copy_file",
                "Copy a file to a new location within the workspace. The destination must not already exist.",
                Params(
                    ("src", "string", "Relative path of the source file.", true),
                    ("dst", "string", "Relative path for the copy.",       true))),

            new ToolDefinition(
                "get_file_info",
                "Get metadata about a file: name, size, extension, creation date, and last modified date.",
                Params(("path", "string", "Relative path to the file within the workspace.", true))),

            new ToolDefinition(
                "search",
                "Search for a text query across all filenames and file contents in the workspace. Returns matching filenames and matching lines with line numbers.",
                Params(
                    ("query", "string", "Text to search for (case-insensitive).",                              true),
                    ("path",  "string", "Subdirectory to search within. Use \".\" for the workspace root.", false))),

            new ToolDefinition(
                "get_datetime",
                "Get the current local date and time.",
                new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray() }),

            new ToolDefinition(
                "open_file",
                "Open a file in the workspace using the user's default application (e.g. opens .txt in Notepad, .pdf in a PDF viewer). Always requires user confirmation before opening.",
                Params(("path", "string", "Relative path to the file within the workspace.", true))),
        ];
    }
}

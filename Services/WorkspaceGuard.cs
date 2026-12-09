using System.IO;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

public static class WorkspaceGuard
{
    public static string Validate(string rawPath, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.WorkspaceFolder))
            throw new InvalidOperationException(
                "No workspace folder configured. Set one in Settings → Agent Tools.");

        // TrimEnd: a workspace stored with a trailing slash ("D:\Work\") would otherwise
        // make the prefix check below ("D:\Work\\" + separator) reject every valid path
        var workspace = Path.GetFullPath(settings.WorkspaceFolder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full      = Path.GetFullPath(Path.Combine(workspace, rawPath));

        // Reject paths that escape the workspace root
        if (!full.StartsWith(workspace + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !full.Equals(workspace, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"Path is outside the workspace.\n  Workspace: {workspace}\n  Requested: {full}");
        }

        // A ':' after the drive names an NTFS alternate data stream ("notes.txt:hidden"): data Explorer never
        // shows, and a way to hide a program inside an ordinary-looking file. Never needed for real work.
        if (full.IndexOf(':', 2) >= 0)
            throw new UnauthorizedAccessException("File names can't contain ':'.");

        // Lexical checks don't see symlinks/junctions: reject any existing reparse point between
        // the workspace root (exclusive) and the target (inclusive). Missing components are fine.
        var current = full;
        while (current.Length > workspace.Length
               && !current.Equals(workspace, StringComparison.OrdinalIgnoreCase))
        {
            bool reparse;
            try
            {
                reparse = (File.Exists(current) || Directory.Exists(current))
                          && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0;
            }
            catch (IOException) { reparse = false; /* can't see it at all: the operation itself will fail */ }
            if (reparse)
            {
                // OneDrive's files (and other cloud or deduplicated ones) are reparse points too, but aren't links:
                // only a symlink or junction has a target to lead elsewhere. One whose target can't be read is refused,
                // never followed.
                string? target;
                try { target = Directory.Exists(current) ? new DirectoryInfo(current).LinkTarget : new FileInfo(current).LinkTarget; }
                catch (IOException) { target = "(unreadable)"; }
                if (target is not null)
                    throw new UnauthorizedAccessException(
                        "That path goes through a shortcut or linked folder (symlink/junction), " +
                        "which could lead outside the workspace, so it isn't allowed.");
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Length >= current.Length) break;
            current = parent;
        }

        return full;
    }
}

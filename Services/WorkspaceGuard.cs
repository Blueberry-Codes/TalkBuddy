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

        var workspace = Path.GetFullPath(settings.WorkspaceFolder);
        var full      = Path.GetFullPath(Path.Combine(workspace, rawPath));

        // Reject paths that escape the workspace root
        if (!full.StartsWith(workspace + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !full.Equals(workspace, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"Path is outside the workspace.\n  Workspace: {workspace}\n  Requested: {full}");
        }

        return full;
    }
}

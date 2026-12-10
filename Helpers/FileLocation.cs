using System.Diagnostics;
using System.IO;

namespace TalkBuddy.Helpers;

/// <summary>
/// Opens File Explorer: at a file with it selected ("Show in folder"), or at a folder. The one place every window
/// does this (Album, Lightbox, chat pictures, Video Studio, dependency checker). The checks swap <see cref="Launch"/>
/// so they never open a real Explorer window.
/// </summary>
internal static class FileLocation
{
    internal static Action<ProcessStartInfo> Launch { get; set; } = psi => Process.Start(psi)?.Dispose();

    /// <summary>
    /// Explorer at the file's folder with the file selected; at the folder alone when the file has gone.
    /// Returns null when Explorer opened, else a short reason for the status line.
    /// </summary>
    public static string? Show(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full))
            {
                Launch(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
                return null;
            }
            var folder = Path.GetDirectoryName(full);
            if (folder is null || !Directory.Exists(folder)) return "the file and its folder aren't there any more.";
            Launch(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Explorer at a folder, made first when it doesn't exist yet. Returns null when it opened, else why not.</summary>
    public static string? Open(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "no folder is set.";
        try
        {
            Directory.CreateDirectory(folder);
            Launch(new ProcessStartInfo("explorer.exe", $"\"{Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))}\"") { UseShellExecute = true });
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}

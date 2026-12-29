using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace TalkBuddy.Services;

/// <summary>Applies already verified update payloads to the existing portable TalkBuddy folder.</summary>
internal static class UpdateFileInstaller
{
    private const string ApplyFlag = "--apply-update";
    private const string FinishFlag = "--finish-update";
    private static readonly string[] PreservedFolders = ["engine", "picture-engine", "voice", "voices"];

    internal static bool TryRunCommand(string[] args)
    {
        if (args.Length == 0) return false;
        if (!args[0].Equals(ApplyFlag, StringComparison.OrdinalIgnoreCase)) return false;
        Environment.ExitCode = Apply(args);
        return true;
    }

    internal static bool TryFinishCommand(string[] args)
    {
        if (args.Length == 0 || !args[0].Equals(FinishFlag, StringComparison.OrdinalIgnoreCase)) return false;
        Finish(args);
        return true;
    }

    private static int Apply(string[] args)
    {
        string? work = null;
        var safeWork = false;
        var filesApplied = false;
        try
        {
            if (args.Length != 7 || !int.TryParse(args[6], out var helperPid) || helperPid <= 0)
                throw new InvalidOperationException("The update request is incomplete. Please try again from the Updates card.");
            var install = Path.GetFullPath(args[1]);
            work = Path.GetFullPath(args[2]);
            if (!IsUpdateWorkFolder(work))
                throw new InvalidOperationException("The update staging folder is not a TalkBuddy update folder.");
            safeWork = true;
            if (!File.Exists(Path.Combine(install, "TalkBuddy.exe")) || !File.Exists(Path.Combine(install, "TalkBuddyOnline.exe")))
                throw new InvalidOperationException("TalkBuddy's install folder is missing one of its programs.");

            var app = OptionalStage(args[3], work, "app");
            var chat = OptionalStage(args[4], work, "chat");
            var picture = OptionalStage(args[5], work, "picture");
            if (app is null && chat is null && picture is null) throw new InvalidOperationException("No update files were selected.");
            if (app is not null && (!File.Exists(Path.Combine(app, "TalkBuddy.exe")) || !File.Exists(Path.Combine(app, "TalkBuddyOnline.exe"))))
                throw new InvalidDataException("The staged app update is incomplete.");
            if (chat is not null && !File.Exists(Path.Combine(chat, "engine", "llama-server.exe")))
                throw new InvalidDataException("The staged chat engine is incomplete.");
            if (picture is not null && !File.Exists(Path.Combine(picture, "picture-engine", "sd-server.exe")))
                throw new InvalidDataException("The staged picture engine is incomplete.");

            WaitForHelper(helperPid, Path.Combine(install, "TalkBuddyOnline.exe"));
            WaitForTalkBuddyToClose(install);
            EnsureSpaceForUpdate(install, work, app, chat, picture);
            ApplyStagedFiles(install, work, app, chat, picture);
            filesApplied = true;

            var start = new ProcessStartInfo(Path.Combine(install, "TalkBuddy.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = install,
            };
            start.ArgumentList.Add(FinishFlag);
            start.ArgumentList.Add(work);
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            _ = Process.Start(start) ?? throw new InvalidOperationException("The update finished, but TalkBuddy couldn't be reopened. Start it from your usual shortcut.");
            return 0;
        }
        catch (Exception ex)
        {
            WriteLog("Update didn't finish", ex);
            if (safeWork && ex is not RollbackFailedException) TryDeleteDirectory(work!);
            var nextStep = ex is RollbackFailedException rollbackFailed
                ? $"Automatic restore couldn't finish. Keep the backup files in {rollbackFailed.BackupDirectory} and contact TalkBuddy support."
                : filesApplied
                ? "The update files are in place, but TalkBuddy couldn't reopen. Start it from your usual shortcut."
                : "Your existing TalkBuddy folder was kept. You can try again or use the release page to update by hand.";
            ShowMessage("TalkBuddy couldn't finish the update. " + ex.Message + Environment.NewLine + Environment.NewLine + nextStep,
                "TalkBuddy update", 0x10);
            return 1;
        }
    }

    /// <summary>Copies selected package files and rolls back changed files if a later copy fails.</summary>
    internal static void ApplyStagedFiles(string install, string work, string? app, string? chat, string? picture)
    {
        install = Path.GetFullPath(install);
        work = Path.GetFullPath(work);
        EnsureNoReparsePoints(install, install);
        var rollback = Path.Combine(work, "rollback");
        var changes = new List<Change>();
        try
        {
            if (app is not null)
                CopyTree(app, install, install, work, rollback, changes, skipExistingSouls: true, skipEngineFolders: true,
                    removeStaleFiles: false);
            if (chat is not null)
                CopyTree(Path.Combine(chat, "engine"), Path.Combine(install, "engine"), install, work, rollback, changes,
                    skipExistingSouls: false, skipEngineFolders: false, removeStaleFiles: true);
            if (picture is not null)
                CopyTree(Path.Combine(picture, "picture-engine"), Path.Combine(install, "picture-engine"), install, work, rollback, changes,
                    skipExistingSouls: false, skipEngineFolders: false, removeStaleFiles: true);
            TryDeleteDirectory(rollback);
        }
        catch (Exception applyError)
        {
            var rollbackErrors = new List<Exception>();
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                var change = changes[i];
                try
                {
                    if (change.HadOriginal && change.Backup is not null && File.Exists(change.Backup))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(change.Target)!);
                        File.Copy(change.Backup, change.Target, overwrite: true);
                    }
                    else if (File.Exists(change.Target)) File.Delete(change.Target);
                }
                catch (Exception ex) { rollbackErrors.Add(ex); }
            }
            if (rollbackErrors.Count > 0)
                throw new RollbackFailedException(rollback, new AggregateException("The update failed and some original files could not be restored.",
                    new[] { applyError }.Concat(rollbackErrors)));
            TryDeleteDirectory(rollback);
            throw;
        }
    }

    private static void EnsureSpaceForUpdate(string install, string work, string? app, string? chat, string? picture)
    {
        long backupBytes = 0;
        long temporaryCopyBytes = 0;
        if (app is not null) Count(Path.GetFullPath(app), install, skipExistingSouls: true, skipEngineFolders: true, removeStaleFiles: false);
        if (chat is not null) Count(Path.Combine(chat, "engine"), Path.Combine(install, "engine"), skipExistingSouls: false, skipEngineFolders: false, removeStaleFiles: true);
        if (picture is not null) Count(Path.Combine(picture, "picture-engine"), Path.Combine(install, "picture-engine"), skipExistingSouls: false, skipEngineFolders: false, removeStaleFiles: true);

        var required = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Add(Path.GetPathRoot(Path.GetFullPath(work))!, backupBytes);
        Add(Path.GetPathRoot(Path.GetFullPath(install))!, temporaryCopyBytes);
        const long margin = 256L * 1024 * 1024;
        foreach (var (volume, bytes) in required)
        {
            long available;
            try { available = new DriveInfo(volume).AvailableFreeSpace; }
            catch { continue; }
            if (available < bytes + margin)
                throw new IOException("There isn't enough free space to update safely. Free up some space and try again; TalkBuddy hasn't changed yet.");
        }

        void Add(string volume, long bytes)
        {
            if (bytes <= 0) return;
            required[volume] = checked(required.GetValueOrDefault(volume) + bytes);
        }

        void Count(string sourceRoot, string targetRoot, bool skipExistingSouls, bool skipEngineFolders, bool removeStaleFiles)
        {
            sourceRoot = Path.GetFullPath(sourceRoot);
            targetRoot = Path.GetFullPath(targetRoot);
            EnsureNoReparsePoints(install, targetRoot);
            var sourceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceRoot, source);
                sourceNames.Add(relative);
                var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (skipEngineFolders && PreservedFolders.Contains(first, StringComparer.OrdinalIgnoreCase)) continue;
                var target = Path.GetFullPath(Path.Combine(targetRoot, relative));
                EnsureNoReparsePoints(install, target);
                if (skipExistingSouls && first.Equals("Souls", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) continue;
                if (File.Exists(target))
                {
                    if (FilesEqual(source, target)) continue;
                    backupBytes = checked(backupBytes + new FileInfo(target).Length);
                }
                temporaryCopyBytes = checked(temporaryCopyBytes + new FileInfo(source).Length);
            }
            if (removeStaleFiles && Directory.Exists(targetRoot))
                foreach (var existing in Directory.EnumerateFiles(targetRoot, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(targetRoot, existing);
                    if (sourceNames.Contains(relative)) continue;
                    EnsureNoReparsePoints(install, existing);
                    backupBytes = checked(backupBytes + new FileInfo(existing).Length);
                }
        }
    }

    private static void CopyTree(string sourceRoot, string targetRoot, string installRoot, string work, string rollback,
        List<Change> changes, bool skipExistingSouls, bool skipEngineFolders, bool removeStaleFiles)
    {
        if (!Directory.Exists(sourceRoot)) throw new DirectoryNotFoundException("An update folder is missing: " + sourceRoot);
        sourceRoot = Path.GetFullPath(sourceRoot);
        targetRoot = Path.GetFullPath(targetRoot);
        installRoot = Path.GetFullPath(installRoot);
        EnsureNoReparsePoints(installRoot, targetRoot);
        var sourceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceRoot, source);
            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(x => x == ".."))
                throw new InvalidDataException("An update file is outside its staging folder.");
            var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (skipEngineFolders && PreservedFolders.Contains(first, StringComparer.OrdinalIgnoreCase)) continue;
            sourceNames.Add(relative);
            var target = Path.GetFullPath(Path.Combine(targetRoot, relative));
            var targetPrefix = targetRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!target.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An update file is outside TalkBuddy's install folder.");
            EnsureNoReparsePoints(installRoot, target);
            if (skipExistingSouls && first.Equals("Souls", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) continue;
            if (File.Exists(target) && FilesEqual(source, target)) continue;

            var hadOriginal = File.Exists(target);
            string? backup = null;
            if (hadOriginal)
            {
                backup = Path.Combine(rollback, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(rollback);
                File.Copy(target, backup, overwrite: false);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = Path.Combine(Path.GetDirectoryName(target)!, ".talkbuddy-update-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.Copy(source, temporary, overwrite: false);
                File.Move(temporary, target, overwrite: true);
                changes.Add(new Change(target, backup, hadOriginal));
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            }
        }
        if (removeStaleFiles && Directory.Exists(targetRoot))
            foreach (var existing in Directory.EnumerateFiles(targetRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(targetRoot, existing);
                if (sourceNames.Contains(relative)) continue;
                EnsureNoReparsePoints(installRoot, existing);
                var backup = Path.Combine(rollback, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(rollback);
                File.Copy(existing, backup, overwrite: false);
                File.Delete(existing);
                changes.Add(new Change(existing, backup, HadOriginal: true));
            }
    }

    private static bool FilesEqual(string first, string second)
    {
        var a = new FileInfo(first);
        var b = new FileInfo(second);
        if (a.Length != b.Length) return false;
        using var left = File.OpenRead(first);
        using var right = File.OpenRead(second);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(left), SHA256.HashData(right));
    }

    private static void EnsureNoReparsePoints(string root, string target)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        target = Path.GetFullPath(target);
        var relative = Path.GetRelativePath(root, target);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(x => x == ".."))
            throw new InvalidDataException("An update path leaves TalkBuddy's install folder.");

        Check(root);
        if (relative == ".") return;
        var current = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (Directory.Exists(current) || File.Exists(current)) Check(current);
        }

        static void Check(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("An update folder contains a junction or link. Move the TalkBuddy folder to a regular folder and try again.");
        }
    }

    private static string? OptionalStage(string path, string work, string expectedFolder)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var full = Path.GetFullPath(path);
        var expected = Path.GetFullPath(Path.Combine(work, expectedFolder));
        if (!full.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The update folder doesn't match its selected package.");
        return full;
    }

    private static void WaitForHelper(int pid, string helperPath)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            string? path = null;
            try { path = process.MainModule?.FileName; } catch { }
            if (path is null || !PathEquals(path, helperPath)) return;
            if (!process.WaitForExit(120_000)) throw new TimeoutException("The online helper didn't close. Close it and try the update again.");
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }

    private static void WaitForTalkBuddyToClose(string install)
    {
        var appPath = Path.Combine(install, "TalkBuddy.exe");
        var until = DateTime.UtcNow.AddMinutes(10);
        while (DateTime.UtcNow < until)
        {
            var running = false;
            foreach (var process in Process.GetProcessesByName("TalkBuddy"))
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    try { if (PathEquals(process.MainModule?.FileName, appPath)) { running = true; break; } }
                    catch { }
                }
            }
            if (!running) return;
            Thread.Sleep(500);
        }
        throw new TimeoutException("TalkBuddy is still open. Save your work, close TalkBuddy, then try the update again.");
    }

    private static bool PathEquals(string? first, string second) => first is not null
        && string.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static void Finish(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[2], out var updaterPid) || updaterPid <= 0) return;
        try
        {
            using var updater = Process.GetProcessById(updaterPid);
            if (!updater.WaitForExit(120_000)) return;
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        try
        {
            var work = Path.GetFullPath(args[1]);
            if (IsUpdateWorkFolder(work))
                TryDeleteDirectory(work);
        }
        catch { }
    }

    private static bool IsUpdateWorkFolder(string path)
    {
        var full = Path.GetFullPath(path);
        var tempPrefix = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        const string folderPrefix = "TalkBuddyUpdate-";
        var name = Path.GetFileName(full);
        return full.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase)
            && name.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(name[folderPrefix.Length..], "N", out _);
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static void WriteLog(string what, Exception ex)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "update.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}: {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    private static void ShowMessage(string text, string title, uint type)
    {
        try { _ = MessageBoxW(IntPtr.Zero, text, title, type | 0x00040000); } catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private sealed class RollbackFailedException(string backupDirectory, Exception inner)
        : IOException("The update failed and automatic restore could not restore every file.", inner)
    {
        internal string BackupDirectory { get; } = backupDirectory;
    }

    private sealed record Change(string Target, string? Backup, bool HadOriginal);
}

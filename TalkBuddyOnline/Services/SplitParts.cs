using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Models published in pieces. Two kinds are common on Hugging Face:
/// <list type="bullet">
/// <item>llama.cpp's gguf-split: <c>name-00001-of-00003.gguf</c>. Each part is a real GGUF file; TalkBuddy
/// lists the set once and loads it from the first part, so the parts just need to sit together.</item>
/// <item>plain byte splits: <c>name.gguf.part1of3</c>. The pieces of one file cut in order; they must be joined
/// back into <c>name.gguf</c> before anything can load it.</item>
/// </list>
/// Given a link to any one part, <see cref="From"/> works out the links and file names of all of them.
/// </summary>
public static class SplitParts
{
    public enum Kind { GgufSplit, ByteSplit }

    /// <summary>Every part's link and file name, in order. <see cref="JoinedName"/> is set for byte splits.</summary>
    public sealed record Plan(Kind Kind, IReadOnlyList<string> Urls, IReadOnlyList<string> FileNames, string? JoinedName)
    {
        public int Count => Urls.Count;
    }

    private static readonly Regex GgufSplit = new(@"^(?<stem>.+)-(?<i>\d+)-of-(?<n>\d+)\.gguf$", RegexOptions.IgnoreCase);
    private static readonly Regex ByteSplit = new(@"^(?<stem>.+\.gguf)\.part(?<i>\d+)of(?<n>\d+)$", RegexOptions.IgnoreCase);

    /// <summary>The kind, part number and count when <paramref name="fileName"/> is one part of a split model.</summary>
    public static (Kind Kind, int Part, int Count)? FromFileName(string fileName)
    {
        foreach (var (rx, kind) in new[] { (GgufSplit, Kind.GgufSplit), (ByteSplit, Kind.ByteSplit) })
        {
            var m = rx.Match(fileName);
            if (m.Success && int.TryParse(m.Groups["i"].Value, out var i) && int.TryParse(m.Groups["n"].Value, out var n)
                && n >= 2 && n <= 200 && i >= 1 && i <= n)
                return (kind, i, n);
        }
        return null;
    }

    /// <summary>All parts of the split model <paramref name="url"/> names, or null when it isn't one.</summary>
    public static Plan? From(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Segments.Length == 0) return null;
        var last = Uri.UnescapeDataString(uri.Segments[^1]);
        if (FromFileName(last) is not { } info) return null;

        var m = (info.Kind == Kind.GgufSplit ? GgufSplit : ByteSplit).Match(last);
        // The name comes from the link: "..%5C..%5CStartup%5Cx" would unescape into a path out of the models folder
        var stem = m.Groups["stem"].Value;
        if (stem.Length == 0 || stem != Path.GetFileName(stem) || stem.Contains("..")) return null;
        int width = m.Groups["i"].Value.Length;
        var count = m.Groups["n"].Value;

        var path = uri.AbsolutePath;
        var folderPart = uri.GetLeftPart(UriPartial.Authority) + path[..(path.LastIndexOf('/') + 1)];
        var urls = new List<string>();
        var names = new List<string>();
        for (int i = 1; i <= info.Count; i++)
        {
            var number = i.ToString().PadLeft(width, '0');
            var name = info.Kind == Kind.GgufSplit ? $"{stem}-{number}-of-{count}.gguf" : $"{stem}.part{number}of{count}";
            names.Add(name);
            urls.Add(folderPart + Uri.EscapeDataString(name) + uri.Query);
        }
        return new Plan(info.Kind, urls, names, info.Kind == Kind.ByteSplit ? stem : null);
    }

    /// <summary>
    /// Joins byte-split parts, in order, into <paramref name="joinedPath"/>. Writes "{joined}.joining" first and
    /// only renames it once the result starts like a GGUF model; the parts are deleted after that. Checks free
    /// space first (the joined file is as big as all the parts together).
    /// </summary>
    public static async Task JoinAsync(IReadOnlyList<string> partPaths, string joinedPath, IProgress<double>? progress,
        CancellationToken ct)
    {
        if (File.Exists(joinedPath))
            throw new InvalidOperationException($"\"{Path.GetFileName(joinedPath)}\" already exists, so the parts weren't joined.");
        long total = 0;
        foreach (var p in partPaths) total += new FileInfo(p).Length;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(joinedPath));
            if (!string.IsNullOrEmpty(root) && new DriveInfo(root).AvailableFreeSpace < total)
                throw new IOException($"Joining needs {total / 1e9:F1} GB of free space on {root}, and there isn't that much.");
        }
        catch (IOException) { throw; }
        catch { /* drive info unavailable: try anyway */ }

        var temp = joinedPath + ".joining";
        try
        {
            long done = 0;
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                var buffer = new byte[1 << 20];
                foreach (var part in partPaths)
                {
                    await using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
                    int read;
                    while ((read = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        done += read;
                        progress?.Report(total > 0 ? (double)done / total : 0);
                    }
                }
            }
            if (!StartsWithGguf(temp))
                throw new InvalidOperationException("The joined file isn't a GGUF model, so it wasn't kept. The parts are still there.");
            File.Move(temp, joinedPath);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
        foreach (var part in partPaths)
            try { File.Delete(part); } catch { /* a leftover part is harmless; the joined model is complete */ }
    }

    private static bool StartsWithGguf(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return f.Read(magic) == 4 && magic.SequenceEqual("GGUF"u8);
        }
        catch { return false; }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddyOnline.Services;

/// <summary>Downloads selected release zips, verifies GitHub's SHA-256 digest, and safely stages them.</summary>
public sealed class UpdateInstaller
{
    public sealed record Progress(string Message, double Fraction);
    public sealed record PreparedUpdate(string WorkDirectory, string? AppDirectory, string? ChatDirectory, string? PictureDirectory);

    private const long MaxAssetBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxExpandedBytes = 5L * 1024 * 1024 * 1024;
    private const int MaxEntries = 10_000;
    private static readonly HttpClient DownloadClient = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public event Action<Progress>? ProgressChanged;

    public static bool TalkBuddyIsRunning(string installDirectory)
    {
        var expected = Path.GetFullPath(Path.Combine(installDirectory, "TalkBuddy.exe"));
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("TalkBuddy"))
        {
            using (process)
            {
                try
                {
                    var actual = process.MainModule?.FileName;
                    if (actual is not null && string.Equals(Path.GetFullPath(actual), expected, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { }
            }
        }
        return false;
    }

    public async Task<PreparedUpdate> DownloadAndPrepareAsync(UpdateChecker.Release release,
        bool app, bool chatEngine, bool pictureEngine, CancellationToken ct)
    {
        var selected = new List<(UpdateChecker.Asset Asset, string Folder, string[] Required)>();
        if (app) Add(release.AppZip, "app", ["TalkBuddy.exe", "TalkBuddyOnline.exe"]);
        if (chatEngine) Add(release.ChatEngineZip, "chat", ["engine/llama-server.exe", "engine/build.txt"]);
        if (pictureEngine) Add(release.PictureEngineZip, "picture", ["picture-engine/sd-server.exe", "picture-engine/build.txt"]);
        if (selected.Count == 0) throw new InvalidOperationException("Choose at least one update.");
        if (selected.Any(x => !x.Asset.CanInstall))
            throw new InvalidOperationException("GitHub did not provide a trusted download and SHA-256 check for one of the selected files. Open the release page to update by hand.");
        if (selected.Any(x => x.Asset.Size >= MaxAssetBytes))
            throw new InvalidOperationException("A selected release file is at or above GitHub's 2 GiB file limit.");

        var work = Path.Combine(Path.GetTempPath(), "TalkBuddyUpdate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            long allBytes = selected.Sum(x => x.Asset.Size);
            long completedBytes = 0;
            foreach (var item in selected)
            {
                ct.ThrowIfCancellationRequested();
                var zipPath = Path.Combine(work, item.Folder + ".zip");
                await DownloadAsync(item.Asset, zipPath, completedBytes, allBytes, ct);
                completedBytes += item.Asset.Size;

                var extractTo = Path.Combine(work, item.Folder);
                Directory.CreateDirectory(extractTo);
                ProgressChanged?.Invoke(new Progress("Checking " + item.Asset.Name, (double)completedBytes / allBytes));
                var expandedBytes = ValidateArchive(zipPath, extractTo, item.Required);
                var driveRoot = Path.GetPathRoot(Path.GetFullPath(extractTo))!;
                if (new DriveInfo(driveRoot).AvailableFreeSpace < expandedBytes + 256L * 1024 * 1024)
                    throw new IOException("There isn't enough free space to unpack this update safely. Free up space and try again.");
                ProgressChanged?.Invoke(new Progress("Unpacking " + item.Asset.Name, (double)completedBytes / allBytes));
                await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractTo, Encoding.UTF8, overwriteFiles: false), ct);
                ct.ThrowIfCancellationRequested();
                File.Delete(zipPath);
                ProgressChanged?.Invoke(new Progress("Prepared " + item.Asset.Name, (double)completedBytes / allBytes));
            }

            return new PreparedUpdate(work,
                app ? Path.Combine(work, "app") : null,
                chatEngine ? Path.Combine(work, "chat") : null,
                pictureEngine ? Path.Combine(work, "picture") : null);
        }
        catch
        {
            TryDelete(work);
            throw;
        }

        void Add(UpdateChecker.Asset? asset, string folder, string[] required)
        {
            if (asset is null) throw new InvalidOperationException("That update file isn't available in this release.");
            selected.Add((asset, folder, required));
        }
    }

    internal static long ValidateArchive(string zipPath, string destination, IReadOnlyCollection<string> requiredFiles)
    {
        var destinationRoot = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count == 0 || zip.Entries.Count > MaxEntries)
            throw new InvalidDataException("The release zip has an unexpected number of files.");

        long expanded = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (normalized.StartsWith('/') || Path.IsPathRooted(normalized)
                || normalized.Contains(':') || normalized.Contains('\0')
                || normalized.Split('/').Any(part => part == ".."))
                throw new InvalidDataException("The release zip contains a file outside its folder.");
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000) throw new InvalidDataException("The release zip contains a symbolic link.");
            var full = Path.GetFullPath(Path.Combine(destinationRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The release zip contains a file outside its folder.");
            expanded = checked(expanded + entry.Length);
            if (expanded > MaxExpandedBytes) throw new InvalidDataException("The release zip expands to an unexpectedly large folder.");
            if (!names.Add(normalized.TrimEnd('/'))) throw new InvalidDataException("The release zip contains duplicate file names.");
        }
        foreach (var required in requiredFiles)
            if (!names.Contains(required)) throw new InvalidDataException("The release zip is missing " + required + ".");
        return expanded;
    }

    private async Task DownloadAsync(UpdateChecker.Asset asset, string path, long completedBytes, long allBytes, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        request.Headers.UserAgent.ParseAdd("TalkBuddy-Online");
        request.Headers.Accept.ParseAdd("application/octet-stream");
        using var response = await DownloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var finalUri = response.RequestMessage?.RequestUri;
        if (!IsTrustedDownloadHost(finalUri)) throw new InvalidOperationException("GitHub redirected the download to an untrusted site.");
        if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
            throw new InvalidDataException("The download size doesn't match GitHub's release information.");

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long received = 0;
        long lastProgressBytes = 0;
        var lastProgressAt = DateTime.UtcNow;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct);
            if (read == 0) break;
            received += read;
            if (received > asset.Size) throw new InvalidDataException("The download is larger than GitHub's release information.");
            sha.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            var now = DateTime.UtcNow;
            if (received - lastProgressBytes >= 4L * 1024 * 1024 || now - lastProgressAt >= TimeSpan.FromMilliseconds(250))
            {
                ProgressChanged?.Invoke(new Progress($"Downloading {asset.Name} ({received / 1_000_000:N0} of {asset.Size / 1_000_000:N0} MB)",
                    Math.Clamp((double)(completedBytes + received) / allBytes, 0, 1)));
                lastProgressBytes = received;
                lastProgressAt = now;
            }
        }
        await output.FlushAsync(ct);
        if (received != asset.Size) throw new InvalidDataException("The download ended before the complete release file arrived.");
        var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        if (!actual.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded file failed GitHub's SHA-256 check.");
    }

    private static bool IsTrustedDownloadHost(Uri? uri) => uri is not null && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    internal static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}

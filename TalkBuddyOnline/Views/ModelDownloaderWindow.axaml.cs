using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddyOnline.Models;

namespace TalkBuddyOnline.Views;

public partial class ModelDownloaderWindow : Window
{
    // Long timeout for headers only; content is streamed with CancellationToken
    private static readonly HttpClient _http = new(
        new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10 })
    {
        Timeout    = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders = { { "User-Agent", "TalkBuddy/1.0" } },
    };

    // Extensions that are never model files and should never be downloaded here
    private static readonly HashSet<string> _blockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".msi", ".sh", ".py",
        ".vbs", ".js", ".jar", ".com", ".scr", ".reg", ".inf", ".hta",
        ".zip", ".tar", ".gz", ".7z", ".rar",
    };

    private static readonly HashSet<string> _modelExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gguf", ".safetensors", ".ckpt", ".bin", ".pt", ".pth",
    };

    private readonly SharedSettings     _settings;
    private readonly string?            _prefilledUrl;
    private bool                        _isDownloading;
    private CancellationTokenSource?    _dlCts;

    public ModelDownloaderWindow() : this(null) { }

    public ModelDownloaderWindow(string? prefilledUrl)
    {
        InitializeComponent();
        _settings     = SharedSettings.Load();
        _prefilledUrl = prefilledUrl;
        Opened  += (_, _) =>
        {
            UpdateDestination();
            if (!string.IsNullOrEmpty(_prefilledUrl))
            {
                UrlBox.Text = _prefilledUrl;
                // TextChanged fires automatically; no need to call manually
            }
        };
        Closing += (_, _) => _dlCts?.Cancel();
    }

    // ── Destination logic ─────────────────────────────────────────────────────

    private string GetDestFolder() =>
        RbChat.IsChecked    == true ? _settings.ModelsFolder       :
        RbImage.IsChecked   == true ? _settings.ImageModelsFolder   :
        RbVae.IsChecked     == true ? _settings.ImageModelsFolder   : // VAE lives with image models
        RbEncoder.IsChecked == true ? _settings.TextEncodersFolder  :
        _settings.ModelsFolder;

    private string GetFolderSettingName() =>
        RbChat.IsChecked    == true ? "Models Folder"        :
        RbImage.IsChecked   == true ? "Image Models Folder"  :
        RbVae.IsChecked     == true ? "Image Models Folder"  :
        RbEncoder.IsChecked == true ? "Text Encoders Folder" :
        "Models Folder";

    private void UpdateDestination()
    {
        var folder = GetDestFolder();
        if (string.IsNullOrWhiteSpace(folder))
        {
            DestLabel.Text        = "—";
            DestWarning.Text      = $"⚠  {GetFolderSettingName()} not set — open TalkBuddy → Settings to configure it first";
            DestWarning.IsVisible = true;
        }
        else
        {
            DestLabel.Text        = folder;
            DestWarning.IsVisible = false;
        }
        RefreshActionBtn();
    }

    private void RefreshActionBtn()
    {
        if (_isDownloading) return;
        var url = UrlBox.Text?.Trim() ?? "";
        ActionBtn.IsEnabled = ValidateUrl(url) == null && !string.IsNullOrWhiteSpace(GetDestFolder());
    }

    private void AutoSelectTypeFromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        string ext;
        try { ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant(); }
        catch { return; }

        switch (ext)
        {
            case ".gguf":         RbChat.IsChecked  = true; break;
            case ".safetensors":
            case ".ckpt":         RbImage.IsChecked = true; break;
        }
    }

    // ── Validation ────────────────────────────────────────────────────────────

    private static string? ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "No URL.";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return "That doesn't look like a valid URL.";
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return "Only HTTPS links are allowed. Paste a link that starts with https://";
        return null;
    }

    // Ensures the resolved path is inside folder (guards against Content-Disposition path traversal)
    private static bool PathIsUnderFolder(string filePath, string folder)
    {
        var normalFile   = Path.GetFullPath(filePath);
        var normalFolder = Path.GetFullPath(folder);
        if (!normalFolder.EndsWith(Path.DirectorySeparatorChar))
            normalFolder += Path.DirectorySeparatorChar;
        return normalFile.StartsWith(normalFolder, StringComparison.OrdinalIgnoreCase);
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void TypeChanged(object? sender, RoutedEventArgs e) => UpdateDestination();

    private void UrlBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var url = UrlBox.Text?.Trim() ?? "";

        // Show HTTPS warning for http:// (only http, not file:// or other schemes — those get blocked at download)
        HttpWarning.IsVisible = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

        // Show pickle warning for .ckpt URLs — format lets user make an informed choice
        CkptWarning.IsVisible = url.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase);

        AutoSelectTypeFromUrl(url); // may flip radio button
        UpdateDestination();        // updates dest label + RefreshActionBtn, exactly once
    }

    private async void PasteBtn_Click(object? sender, RoutedEventArgs e)
    {
        var text = await Clipboard!.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
            UrlBox.Text = text.Trim();
    }

    private async void ActionBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _dlCts?.Cancel();
            return;
        }

        var url = UrlBox.Text?.Trim() ?? "";
        var urlError = ValidateUrl(url);
        if (urlError != null) { SetStatus(urlError); return; }

        var folder = GetDestFolder();
        if (string.IsNullOrWhiteSpace(folder)) { SetStatus("Set the destination folder in TalkBuddy → Settings first."); return; }

        await DownloadAsync(url, folder);
    }

    // ── Download ──────────────────────────────────────────────────────────────

    private async Task DownloadAsync(string url, string folder)
    {
        _isDownloading = true;
        _dlCts         = new CancellationTokenSource();
        var ct = _dlCts.Token;

        SetDownloadingState(true);
        ShowLog($"Connecting to {url}…");
        SetStatus("Connecting…");

        string? destPath = null;
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            // If the server redirected us to HTTP, abort — download could be MITM'd
            var finalScheme = response.RequestMessage?.RequestUri?.Scheme ?? "https";
            if (!finalScheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The download URL redirected to an insecure HTTP address. Aborting to protect your download.");

            var filename = ExtractFilename(response, url);

            // Block known-dangerous extensions regardless of what the user selected
            var ext = Path.GetExtension(filename);
            if (_blockedExtensions.Contains(ext))
                throw new InvalidOperationException(
                    $"The server is sending a '{ext}' file, which is not a model format. Download cancelled for your safety.");

            if (!_modelExtensions.Contains(ext) && !string.IsNullOrEmpty(ext))
                ShowLog($"⚠ Note: '{ext}' is an unusual extension for a model file. Continuing anyway.");

            destPath = Path.Combine(folder, filename);

            // Abort if Content-Disposition tried to escape the destination folder
            if (!PathIsUnderFolder(destPath, folder))
                throw new InvalidOperationException(
                    "The server specified a path that would save the file outside your models folder. Download cancelled for your safety.");

            Directory.CreateDirectory(folder);

            var totalBytes = response.Content.Headers.ContentLength ?? -1L;
            ShowLog($"File: {filename}");
            ShowLog(totalBytes > 0 ? $"Size: {FormatBytes(totalBytes)}" : "Size: unknown");

            // Disk space check
            if (totalBytes > 0)
            {
                try
                {
                    var root = Path.GetPathRoot(folder);
                    if (!string.IsNullOrEmpty(root))
                    {
                        var drive = new DriveInfo(root);
                        var needed = totalBytes + 1_073_741_824L; // file + 1GB buffer
                        if (drive.AvailableFreeSpace < needed)
                            ShowLog($"⚠ Low disk space: {FormatBytes(drive.AvailableFreeSpace)} free, need ~{FormatBytes(needed)}. Download may fail.");
                    }
                }
                catch { /* DriveInfo unavailable — non-fatal */ }
            }

            if (totalBytes > 25_000_000_000L)
                ShowLog($"⚠ Large file: {FormatBytes(totalBytes)}. This will take a while.");

            ShowLog($"Saving to: {destPath}");
            SetStatus($"Downloading {filename}…");

            using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            using var fileStream    = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var  buffer     = new byte[81920];
            long downloaded = 0;
            var  startTime  = DateTime.UtcNow;
            int  read;

            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                downloaded += read;
                UpdateProgress(downloaded, totalBytes, startTime);
            }

            ShowLog($"✓ Done!  →  {destPath}");
            SetStatus($"Downloaded to {folder}");
            DownloadProgress.Value = 100;
        }
        catch (OperationCanceledException)
        {
            ShowLog("Cancelled.");
            SetStatus("Download cancelled");
            DownloadProgress.Value = 0;
            try { if (destPath != null && File.Exists(destPath)) File.Delete(destPath); } catch { }
        }
        catch (HttpRequestException ex)
        {
            ShowLog($"Network error: {ex.Message}");
            SetStatus("Download failed — check the URL and your connection");
        }
        catch (InvalidOperationException ex)
        {
            ShowLog($"🛑 Blocked: {ex.Message}");
            SetStatus("Download blocked — see log for details");
        }
        catch (Exception ex)
        {
            ShowLog($"Error: {ex.Message}");
            SetStatus("Download failed");
        }
        finally
        {
            _isDownloading = false;
            _dlCts?.Dispose();
            _dlCts = null;
            SetDownloadingState(false);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void SetDownloadingState(bool downloading)
    {
        ActionBtn.Content   = downloading ? "⏹ Cancel" : "⬇ Download";
        ActionBtn.IsEnabled = true;
        UrlBox.IsEnabled    = !downloading;
        RbChat.IsEnabled    = !downloading;
        RbImage.IsEnabled   = !downloading;
        RbVae.IsEnabled     = !downloading;
        RbEncoder.IsEnabled = !downloading;
        PasteBtn.IsEnabled  = !downloading;

        DownloadProgress.IsVisible = downloading;
        ProgressLabel.IsVisible    = downloading;
        if (!downloading) DownloadProgress.Value = 0;
    }

    private void UpdateProgress(long downloaded, long total, DateTime startTime)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var elapsed  = (DateTime.UtcNow - startTime).TotalSeconds;
            var speedBps = elapsed > 0.5 ? downloaded / elapsed : 0;

            double pct = total > 0 ? (double)downloaded / total * 100 : 0;
            DownloadProgress.Value = pct;

            var dlStr    = FormatBytes(downloaded);
            var totalStr = total > 0 ? $" / {FormatBytes(total)}" : "";
            var speedStr = speedBps > 0 ? $"  ·  {speedBps / 1_000_000.0:F1} MB/s" : "";

            string etaStr = "";
            if (speedBps > 0 && total > 0)
            {
                var remaining = (total - downloaded) / speedBps;
                etaStr = remaining < 60
                    ? $"  ·  {remaining:F0}s left"
                    : $"  ·  {remaining / 60:F0}m {remaining % 60:F0}s left";
            }

            ProgressLabel.Text = $"{dlStr}{totalStr}{speedStr}{etaStr}";
        });
    }

    private void ShowLog(string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LogSectionLabel.IsVisible = true;
            LogBorder.IsVisible       = true;
            LogText.Text += line + "\n";
            LogScroll.Offset = new Vector(0, double.MaxValue);
        });
    }

    private void SetStatus(string text) =>
        Dispatcher.UIThread.Post(() => StatusLabel.Text = text);

    private static string ExtractFilename(HttpResponseMessage response, string url)
    {
        string raw;
        var cd = response.Content.Headers.ContentDisposition;
        if (!string.IsNullOrWhiteSpace(cd?.FileNameStar))      raw = cd.FileNameStar;
        else if (!string.IsNullOrWhiteSpace(cd?.FileName))      raw = cd.FileName.Trim('"');
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var seg = uri.Segments[^1].TrimEnd('/');
            raw = string.IsNullOrEmpty(seg) ? "downloaded_model.bin" : Uri.UnescapeDataString(seg);
        }
        else raw = "downloaded_model.bin";

        // Path.GetFileName strips any directory component, blocking ../../ traversal from Content-Disposition
        var name = Path.GetFileName(Sanitize(raw));
        return string.IsNullOrEmpty(name) ? "downloaded_model.bin" : name;
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(Array.ConvertAll(name.ToCharArray(),
            c => Array.IndexOf(invalid, c) >= 0 ? '_' : c));
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000.0:F1} GB" :
        bytes >= 1_000_000     ? $"{bytes / 1_000_000.0:F0} MB"     :
        bytes >= 1_000         ? $"{bytes / 1_000.0:F0} KB"          :
                                 $"{bytes} B";
}

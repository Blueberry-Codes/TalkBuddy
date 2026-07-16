using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TalkBuddyOnline.Models;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace TalkBuddyOnline.Views;

public partial class LlamaCppSetupWindow : Window
{
    private static readonly HttpClient _http   = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly Regex      _ansiRx = new(@"\x1B\[[0-9;]*[mGKHFJA-Za-z]", RegexOptions.Compiled);

    // Persisted across window opens so the server keeps running
    private static Process? _serverProcess;
    private static string   _binaryPath = "";

    private CancellationTokenSource? _streamCts;
    private readonly SharedSettings _settings;

    public LlamaCppSetupWindow()
    {
        InitializeComponent();
        _settings = SharedSettings.Load();

        Opened  += async (_, _) => await RefreshAsync();
        Closing += (_, _) => _streamCts?.Cancel(); // stop log streaming on close, but don't kill server
    }

    // ── Status refresh ────────────────────────────────────────────────────────

    private async Task RefreshAsync()
    {
        SetStatus("Checking…");
        SetDot(BinaryDot, "wait");
        SetDot(ServerDot,  "wait");

        ScanModels();
        await Task.WhenAll(CheckBinaryAsync(), CheckServerAsync());
    }

    private async Task CheckBinaryAsync()
    {
        // 1. Try the cached path
        if (!string.IsNullOrEmpty(_binaryPath) && File.Exists(_binaryPath))
        {
            ShowBinaryFound(_binaryPath);
            return;
        }

        // 2. Try "llama-server" on PATH
        var found = await TryFindOnPathAsync("llama-server") ?? await TryFindOnPathAsync("llama-server.exe");
        if (found is not null)
        {
            _binaryPath = found;
            ShowBinaryFound(found);
            return;
        }

        // 3. Not found
        _binaryPath = "";
        SetDot(BinaryDot, "bad");
        BinaryLabel.Text      = "llama-server not found — download it or browse to it";
        BrowseBinaryBtn.IsVisible = true;
        GetLlamaCppBtn.IsVisible  = true;
        StartBtn.IsVisible        = false;
        SetStatus("llama-server not found — download it from GitHub, then Browse… to locate it");
    }

    private void ShowBinaryFound(string path)
    {
        SetDot(BinaryDot, "ok");
        BinaryLabel.Text      = $"Found: {Path.GetFileName(path)}";
        BrowseBinaryBtn.IsVisible = true;   // allow changing
        GetLlamaCppBtn.IsVisible  = false;
    }

    private async Task CheckServerAsync()
    {
        // Check if already running (from a previous launch in this session or externally)
        bool running = await IsServerRunningAsync();

        if (running)
        {
            SetDot(ServerDot, "ok");
            var port = PortBox.Text?.Trim() ?? "8080";
            ServerLabel.Text   = $"Server running at localhost:{port}";
            StartBtn.IsVisible = false;
            StopBtn.IsVisible  = _serverProcess is not null && !_serverProcess.HasExited;
            SetStatus("Ready  ·  switch TalkBuddy to llama.cpp backend in Settings");
        }
        else
        {
            SetDot(ServerDot, "wait");
            ServerLabel.Text   = "Server not running";
            StartBtn.IsVisible = !string.IsNullOrEmpty(_binaryPath);
            StopBtn.IsVisible  = false;
            SetStatus(string.IsNullOrEmpty(_binaryPath)
                ? "Locate llama-server first, then Start the server"
                : "Ready to start — pick a model and click ▶ Start");
        }
    }

    private async Task<bool> IsServerRunningAsync()
    {
        var port = PortBox.Text?.Trim() ?? "8080";
        try
        {
            using var cts  = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var resp = await _http.GetAsync($"http://localhost:{port}/health", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _http.GetAsync($"http://localhost:{port}/v1/models", cts.Token);
                return true;
            }
            catch { return false; }
        }
    }

    // ── Model scan ────────────────────────────────────────────────────────────

    private void ScanModels()
    {
        var folder = _settings.ModelsFolder;
        if (!Directory.Exists(folder))
        {
            ModelsFolderHint.Text    = "Set your Models Folder in TalkBuddy → Settings → Local Models to see GGUFs here.";
            ModelsFolderHint.IsVisible = true;
            return;
        }

        var files = Directory.GetFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly)
            .Where(f => !Path.GetFileName(f).StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList();

        var prev = ModelCombo.SelectedItem as string;
        ModelCombo.Items.Clear();
        foreach (var f in files) ModelCombo.Items.Add(Path.GetFileName(f));

        if (files.Count > 0)
        {
            ModelCombo.SelectedItem = files.Any(f => Path.GetFileName(f) == prev)
                ? prev
                : ModelCombo.Items[0];
            ModelsFolderHint.IsVisible = false;
        }
        else
        {
            ModelsFolderHint.Text      = $"No .gguf files found in: {folder}";
            ModelsFolderHint.IsVisible = true;
        }
    }

    // ── Server start / stop ───────────────────────────────────────────────────

    private async void StartBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_binaryPath))
        {
            SetStatus("No llama-server binary — browse to it first");
            return;
        }

        var modelName = ModelCombo.SelectedItem as string;
        if (string.IsNullOrEmpty(modelName))
        {
            SetStatus("Select a model first");
            return;
        }

        var modelPath = Path.Combine(_settings.ModelsFolder, modelName);
        if (!File.Exists(modelPath))
        {
            SetStatus("Model file not found — try scanning again");
            return;
        }

        var port      = PortBox.Text?.Trim()      ?? "8080";
        var gpuLayers = GpuLayersBox.Text?.Trim() ?? "99";
        var args      = $"-m \"{modelPath}\" --port {port} -ngl {gpuLayers} --log-disable";

        StartBtn.IsEnabled = false;
        SetDot(ServerDot, "wait");
        ServerLabel.Text = "Starting…";
        LogSectionLabel.IsVisible = true;
        LogBorder.IsVisible       = true;
        LogText.Text = $"$ llama-server {args}\n";

        try
        {
            // Kill any previously managed process
            if (_serverProcess is not null && !_serverProcess.HasExited)
            {
                try { _serverProcess.Kill(entireProcessTree: true); } catch { }
            }

            var psi = new ProcessStartInfo
            {
                FileName               = _binaryPath,
                Arguments              = args,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
            };

            _serverProcess = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start llama-server process.");

            _streamCts = new CancellationTokenSource();
            var ct = _streamCts.Token;

            // Stream logs without blocking the UI
            _ = StreamToLogAsync(_serverProcess.StandardOutput, ct);
            _ = StreamToLogAsync(_serverProcess.StandardError,  ct);

            // Poll until the server responds — model loading can take several minutes for large GGUF files
            SetStatus("Loading model… this can take several minutes for large files");
            for (int i = 0; i < 240 && !await IsServerRunningAsync(); i++)
            {
                if (_serverProcess.HasExited) break;
                if (i > 0 && i % 30 == 0)
                    SetStatus($"Still loading… ({i * 2}s elapsed)");
                await Task.Delay(2000);
            }

            await CheckServerAsync();
            StartBtn.IsEnabled = true; // re-enable if server failed to come up
        }
        catch (Exception ex)
        {
            SetDot(ServerDot, "bad");
            ServerLabel.Text = $"Failed to start: {ex.Message}";
            AppendLog($"Error: {ex.Message}");
            StartBtn.IsEnabled = true;
            SetStatus("Could not start server — check the log above");
        }
    }

    private void StopBtn_Click(object? sender, RoutedEventArgs e)
    {
        _streamCts?.Cancel();
        if (_serverProcess is not null && !_serverProcess.HasExited)
        {
            try { _serverProcess.Kill(entireProcessTree: true); } catch { }
        }
        _serverProcess = null;
        SetDot(ServerDot, "wait");
        ServerLabel.Text   = "Server stopped";
        StartBtn.IsVisible = true;
        StartBtn.IsEnabled = true;
        StopBtn.IsVisible  = false;
        AppendLog("Server stopped.");
        SetStatus("Server stopped");
    }

    // ── Log streaming ─────────────────────────────────────────────────────────

    private async Task StreamToLogAsync(StreamReader reader, CancellationToken ct)
    {
        // Buffer lines and flush at most every 300ms so rapid log output can't jam the UI thread.
        var buffer = new System.Text.StringBuilder();
        var sw     = System.Diagnostics.Stopwatch.StartNew();

        void Flush()
        {
            if (buffer.Length == 0) return;
            var chunk = buffer.ToString().TrimEnd();
            buffer.Clear();
            Dispatcher.UIThread.Post(() => AppendLog(chunk));
        }

        try
        {
            while (!reader.EndOfStream && !ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                var clean = _ansiRx.Replace(line, "").Trim();
                if (string.IsNullOrEmpty(clean)) continue;
                buffer.AppendLine(clean);
                if (sw.ElapsedMilliseconds >= 300) { sw.Restart(); Flush(); }
            }
        }
        catch (OperationCanceledException) { }
        catch { }

        Flush();
    }

    private void AppendLog(string line)
    {
        void Do()
        {
            LogText.Text += line + "\n";
            LogScroll.Offset = new Vector(LogScroll.Offset.X, double.MaxValue);
        }
        if (Dispatcher.UIThread.CheckAccess()) Do();
        else Dispatcher.UIThread.Post(Do);
    }

    // ── Button handlers ───────────────────────────────────────────────────────

    private async void CheckBtn_Click(object? sender, RoutedEventArgs e)
    {
        CheckBtn.IsEnabled = false;
        await RefreshAsync();
        CheckBtn.IsEnabled = true;
    }

    private async void BrowseBinaryBtn_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title        = "Locate llama-server.exe",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Executable") { Patterns = ["llama-server.exe", "llama-server"] },
                new FilePickerFileType("All files")  { Patterns = ["*.*"] }
            ]
        });

        if (files.Count < 1) return;
        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        _binaryPath = path;
        ShowBinaryFound(path);
        StartBtn.IsVisible = true;
        GetLlamaCppBtn.IsVisible = false;
        SetStatus("Binary located — select a model and click ▶ Start");
    }

    private async void GetLlamaCppBtn_Click(object? sender, RoutedEventArgs e)
    {
        GetLlamaCppBtn.IsEnabled  = false;
        BrowseBinaryBtn.IsEnabled = false;
        LogSectionLabel.IsVisible = true;
        LogBorder.IsVisible       = true;
        LogText.Text              = "";
        SetStatus("Querying GitHub for the latest release…");

        try
        {
            await AutoInstallLlamaCppAsync();
        }
        catch (Exception ex)
        {
            AppendLog($"\nFailed: {ex.Message}");
            SetStatus("Auto-install failed — see log, or use Browse… to locate llama-server.exe manually");
            GetLlamaCppBtn.IsEnabled = true;
        }
        finally
        {
            BrowseBinaryBtn.IsEnabled = true;
        }
    }

    private async Task AutoInstallLlamaCppAsync()
    {
        // ── 1. Query GitHub API ───────────────────────────────────────────────
        using var apiClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        apiClient.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy/1.0");

        AppendLog("Fetching latest llama.cpp release from GitHub…");
        var json = await apiClient.GetStringAsync(
            "https://api.github.com/repos/ggerganov/llama.cpp/releases/latest");

        using var doc    = JsonDocument.Parse(json);
        var       assets = doc.RootElement.GetProperty("assets");

        string? binaryUrl = null, binaryName = null;
        string? cudartUrl = null, cudartName = null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            var url  = asset.GetProperty("browser_download_url").GetString() ?? "";

            // Main binary zip: llama-bXXXX-bin-win-cuda-*.zip  (NOT cudart-)
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && name.Contains("bin-win", StringComparison.OrdinalIgnoreCase)
                && name.Contains("cuda",    StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("cudart", StringComparison.OrdinalIgnoreCase))
            {
                binaryUrl  ??= url;
                binaryName ??= name;
            }
            // CUDA runtime DLLs: cudart-llama-bin-win-cuda-*.zip
            else if (name.StartsWith("cudart-llama", StringComparison.OrdinalIgnoreCase)
                     && name.Contains("win", StringComparison.OrdinalIgnoreCase)
                     && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                cudartUrl  ??= url;
                cudartName ??= name;
            }
        }

        if (binaryUrl is null)
            throw new InvalidOperationException(
                "No Windows CUDA release found on GitHub. Check your internet or install manually.");

        // ── 2. Prepare install folder ─────────────────────────────────────────
        var installDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TalkBuddy", "Tools", "llama.cpp");
        Directory.CreateDirectory(installDir);

        AppendLog($"Install folder: {installDir}");
        AppendLog($"Found release:  {binaryName}");

        // ── 3. Download + extract CUDA runtime DLLs ───────────────────────────
        if (cudartUrl is not null)
        {
            AppendLog($"\n[1/2] CUDA runtime: {cudartName}");
            var cudartZip = Path.Combine(installDir, cudartName!);
            await DownloadFileAsync(cudartUrl, cudartZip);
            AppendLog("Extracting…");
            await ExtractZipFlatAsync(cudartZip, installDir);
            File.Delete(cudartZip);
        }

        // ── 4. Download + extract main binary ─────────────────────────────────
        AppendLog($"\n[{(cudartUrl is null ? "1" : "2")}/2] Binary: {binaryName}");
        var binaryZip = Path.Combine(installDir, binaryName!);
        await DownloadFileAsync(binaryUrl, binaryZip);
        AppendLog("Extracting…");
        await ExtractZipFlatAsync(binaryZip, installDir);
        File.Delete(binaryZip);

        // ── 5. Locate llama-server.exe ────────────────────────────────────────
        var serverExe = Directory.GetFiles(installDir, "llama-server.exe", SearchOption.AllDirectories)
                                 .FirstOrDefault();
        if (serverExe is null)
            throw new InvalidOperationException(
                "llama-server.exe not found after extraction — the release package may have changed its layout.");

        _binaryPath = serverExe;
        AppendLog($"\n✓  Ready: {serverExe}");

        Dispatcher.UIThread.Post(() =>
        {
            ShowBinaryFound(serverExe);
            GetLlamaCppBtn.IsVisible = false;
            StartBtn.IsVisible       = ModelCombo.SelectedItem is not null;
            SetStatus("Installed! Select a model and click ▶ Start");
        });
    }

    private async Task DownloadFileAsync(string url, string destPath)
    {
        using var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        dlClient.DefaultRequestHeaders.Add("User-Agent", "TalkBuddy/1.0");

        using var resp = await dlClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
        if (totalBytes > 0)
            AppendLog($"Size: {totalBytes / 1_048_576} MB — this may take a few minutes…");
        else
            AppendLog("Downloading (size unknown)…");

        using var src  = await resp.Content.ReadAsStreamAsync();
        using var dest = File.Create(destPath);
        var buf        = new byte[81920];
        var downloaded = 0L;
        var lastPct    = -1;
        int n;

        while ((n = await src.ReadAsync(buf)) > 0)
        {
            await dest.WriteAsync(buf.AsMemory(0, n));
            downloaded += n;

            if (totalBytes > 0)
            {
                var pct = (int)(downloaded * 100 / totalBytes);
                if (pct / 10 != lastPct / 10)
                {
                    lastPct = pct;
                    AppendLog($"  {pct}%  —  {downloaded / 1_048_576} / {totalBytes / 1_048_576} MB");
                }
            }
        }

        AppendLog($"  Done — {downloaded / 1_048_576} MB");
    }

    private static async Task ExtractZipFlatAsync(string zipPath, string destDir)
    {
        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(zipPath);

            // Detect a shared root directory and strip it so everything lands flat
            string? stripPrefix = null;
            var firstFile = zip.Entries.FirstOrDefault(e => !string.IsNullOrEmpty(e.Name));
            if (firstFile is not null)
            {
                var slash = firstFile.FullName.IndexOf('/');
                if (slash > 0)
                {
                    var prefix = firstFile.FullName[..(slash + 1)];
                    if (zip.Entries.All(e => string.IsNullOrEmpty(e.Name) || e.FullName.StartsWith(prefix)))
                        stripPrefix = prefix;
                }
            }

            // Canonical destination root for the zip-slip check below
            var destRoot = Path.GetFullPath(destDir + Path.DirectorySeparatorChar);

            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var rel  = stripPrefix is not null && entry.FullName.StartsWith(stripPrefix)
                    ? entry.FullName[stripPrefix.Length..]
                    : entry.FullName;
                if (string.IsNullOrEmpty(rel)) continue;
                var dest = Path.GetFullPath(Path.Combine(destDir, rel.Replace('/', Path.DirectorySeparatorChar)));

                // Zip-slip guard: an entry named "..\..\evil.exe" (or an absolute path) must
                // never write outside the destination folder — skip it rather than extract it
                if (!dest.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase)) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
        });
    }

    private void ScanModelsBtn_Click(object? sender, RoutedEventArgs e)
    {
        // Reload settings in case the user updated the models folder in TalkBuddy
        var fresh = SharedSettings.Load();
        _settings.ModelsFolder = fresh.ModelsFolder;
        ScanModels();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task<string?> TryFindOnPathAsync(string exe)
    {
        try
        {
            var psi = new ProcessStartInfo("where", exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var output = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0) return null;
            var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return File.Exists(line) ? line : null;
        }
        catch { return null; }
    }

    private void SetStatus(string text) => StatusLabel.Text = text;

    private void SetDot(Ellipse dot, string state)
    {
        dot.Fill = new SolidColorBrush(Color.Parse(state switch
        {
            "ok"  => "#4CAF50",
            "bad" => "#F44336",
            _     => "#FF9800",
        }));
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using TalkBuddyOnline.Models;

namespace TalkBuddyOnline.Views;

public partial class OllamaSetupWindow : Window
{
    private static readonly HttpClient _http    = new() { Timeout = TimeSpan.FromSeconds(8) };

    // Ollama redraws its progress many times a second: the readers keep only the latest, and the window shows it a few
    // times a second (one Post per redraw, each re-laying out the whole log, made long downloads crawl)
    private TalkBuddyOnline.Services.OllamaPullOutput? _pullOutput;
    private TalkBuddyOnline.Services.OllamaPullOutput.Progress? _latestProgress;
    private readonly object _progressGate = new();
    private DispatcherTimer? _progressTimer;

    private bool                        _isPulling;
    private CancellationTokenSource?    _pullCts;
    private Dictionary<string, Button>  _dlBtns  = [];

    // Parameterless ctor required by Avalonia AXAML compiler
    public OllamaSetupWindow()
    {
        InitializeComponent();
        _dlBtns = new Dictionary<string, Button>
        {
            ["mistral"]    = BtnMistral,
            ["qwen2.5:3b"] = BtnQwen3b,
            ["qwen2.5:7b"] = BtnQwen7b,
            ["phi4-mini"]  = BtnPhi4,
        };
        Opened  += async (_, _) => await RefreshStatusAsync();
        Closing += (_, _)       => _pullCts?.Cancel();
    }

    // ── Status check ─────────────────────────────────────────────────────────

    private async Task RefreshStatusAsync()
    {
        SetStatus("Checking…");
        SetDot(InstallDot, "wait");
        SetDot(ServerDot,  "wait");
        InstallLabel.Text = "Checking Ollama install…";
        ServerLabel.Text  = "Checking server…";

        // 1. Is ollama on PATH?
        string? version = await GetOllamaVersionAsync();
        bool ollamaFound = version != null;

        if (ollamaFound)
        {
            SetDot(InstallDot, "ok");
            var versionDisplay = (version ?? "")
                .Replace("ollama version", "", StringComparison.OrdinalIgnoreCase)
                .Trim().TrimStart('v');
            InstallLabel.Text  = $"Ollama installed  ·  v{versionDisplay}";
            GetOllamaBtn.IsVisible = false;
        }
        else
        {
            SetDot(InstallDot, "bad");
            InstallLabel.Text      = "Ollama isn't installed. Get it from ollama.com.";
            GetOllamaBtn.IsVisible = true;
            ServerLabel.Text       = "Not running";
            SetDot(ServerDot, "bad");
            InstalledLabel.Text    = "None yet";
            // Keep download buttons enabled: if the user tries, the log will show a clear error
            SetStatus("Ollama isn't installed. Install it, then press Check again.");
            return;
        }

        // 2. Is the server running?
        bool running = await IsServerRunningAsync();

        if (running)
        {
            SetDot(ServerDot, "ok");
            ServerLabel.Text   = "Server running at localhost:11434";
            StartBtn.IsVisible = false;
            await RefreshInstalledAsync();
        }
        else
        {
            SetDot(ServerDot, "wait");
            ServerLabel.Text   = "Server not running";
            StartBtn.IsVisible = true;
            InstalledLabel.Text = "None yet";
        }

        SetStatus(running ? "Ready" : "Ollama is installed but not running. Press Start.");
    }

    private async Task<string?> GetOllamaVersionAsync()
    {
        // Try "--version" first, then "version" (older Ollama builds use a subcommand)
        foreach (var args in new[] { "--version", "version" })
        {
            try
            {
                var psi = new ProcessStartInfo("ollama", args)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                };
                using var proc = Process.Start(psi);
                if (proc is null) continue;
                var stdout = await proc.StandardOutput.ReadToEndAsync();
                var stderr = await proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();
                if (proc.ExitCode != 0) continue;
                // Some builds write to stderr; take whichever has content
                var text = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Split('\n')[0].Trim();
            }
            catch { /* try next arg */ }
        }
        return null;
    }

    private async Task<bool> IsServerRunningAsync()
    {
        try
        {
            var resp = await _http.GetAsync("http://localhost:11434");
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private async Task RefreshInstalledAsync()
    {
        try
        {
            var json = await _http.GetStringAsync("http://localhost:11434/api/tags");
            using var doc = JsonDocument.Parse(json);
            var names = doc.RootElement
                .GetProperty("models")
                .EnumerateArray()
                .Select(m => m.GetProperty("name").GetString() ?? "")
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList();

            InstalledLabel.Text = names.Count > 0 ? string.Join("  ·  ", names) : "none";

            foreach (var (tag, btn) in _dlBtns)
            {
                // "qwen2.5:3b" is already specific; "mistral" matches "mistral:latest"
                var baseTag = tag.Contains(':') ? tag : tag + ":";
                var installed = names.Any(n => n == tag || n.StartsWith(baseTag) || n.StartsWith(tag + ":"));
                if (installed)
                {
                    btn.Content   = "Installed";
                    btn.IsEnabled = false;
                }
            }
        }
        catch
        {
            InstalledLabel.Text = "None yet";
        }
    }

    // ── Button handlers ───────────────────────────────────────────────────────

    private async void CheckBtn_Click(object? sender, RoutedEventArgs e)
    {
        CheckBtn.IsEnabled = false;
        await RefreshStatusAsync();
        CheckBtn.IsEnabled = true;
    }

    private async void StartBtn_Click(object? sender, RoutedEventArgs e)
    {
        SetStatus("Starting Ollama server…");
        StartBtn.IsEnabled = false;
        try
        {
            using (Process.Start(new ProcessStartInfo("ollama", "serve")
            {
                UseShellExecute = false,
                CreateNoWindow  = true,
            })) { } // dispose handle only: the process keeps running as a background service
            // Poll until server responds or 8 seconds elapse
            for (var i = 0; i < 16 && !await IsServerRunningAsync(); i++)
                await Task.Delay(500);
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Could not start Ollama: {ex.Message}");
        }
        finally
        {
            StartBtn.IsEnabled = true;
        }
    }

    private void GetOllamaBtn_Click(object? sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://ollama.com") { UseShellExecute = true }); }
        catch { }
    }

    private async void DownloadBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (_isPulling) return;
        await PullModelAsync(tag);
    }

    // ── Model pull ────────────────────────────────────────────────────────────

    private async Task PullModelAsync(string tag)
    {
        _isPulling = true;
        _pullCts   = new CancellationTokenSource();
        var ct = _pullCts.Token;

        LogSectionLabel.IsVisible = true;
        LogBorder.IsVisible       = true;
        LogText.Text = $"$ ollama pull {tag}\n";
        CancelPullBtn.IsVisible   = true;
        _pullOutput = new TalkBuddyOnline.Services.OllamaPullOutput();
        lock (_progressGate) _latestProgress = null;
        PullProgress.Value = 0;
        PullProgressText.Text = "Starting…";
        PullProgressPanel.IsVisible = true;
        _progressTimer?.Stop();
        _progressTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => ShowPullProgress());
        _progressTimer.Start();
        // Scroll to reveal the log panel
        ContentScroll.Offset = new Vector(0, double.MaxValue);

        foreach (var btn in _dlBtns.Values) btn.IsEnabled = false;
        SetStatus($"Downloading {tag}…");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName               = "ollama",
                Arguments              = $"pull {tag}",
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
            };

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start ollama process.");

            // Read stdout and stderr concurrently: Ollama sends progress to stderr
            // Task.Run so no synchronous work can ever run on the UI thread
            var t1 = Task.Run(() => StreamToLogAsync(proc.StandardOutput, ct));
            var t2 = Task.Run(() => StreamToLogAsync(proc.StandardError,  ct));
            try
            {
                await Task.WhenAll(t1, t2);
                await proc.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            _progressTimer?.Stop();
            ShowPullProgress();
            if (proc.ExitCode == 0)
            {
                PullProgress.Value = 100;
                AppendLog("Done.");
                SetStatus($"Downloaded {tag}. In TalkBuddy, choose Ollama in Settings > Chat > Chat engine.");
                await RefreshInstalledAsync();
                // Re-enable buttons for models that still aren't installed
                foreach (var (t, b) in _dlBtns)
                    if (b.Content?.ToString() != "Installed")
                        b.IsEnabled = true;
            }
            else
            {
                AppendLog($"The download stopped (exit code {proc.ExitCode}).");
                SetStatus("The download failed. The output above says why.");
                RestoreDownloadButtons();
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("Cancelled.");
            SetStatus("Download cancelled");
            RestoreDownloadButtons();
        }
        catch (Exception ex)
        {
            AppendLog($"Error: {ex.Message}");
            SetStatus("The download failed. Is Ollama installed and running?");
            RestoreDownloadButtons();
        }
        finally
        {
            _progressTimer?.Stop();
            if (PullProgress.Value < 100) PullProgressPanel.IsVisible = false;
            _isPulling = false;
            CancelPullBtn.IsVisible = false;
            _pullCts?.Dispose();
            _pullCts = null;
        }
    }

    private async Task StreamToLogAsync(System.IO.StreamReader reader, CancellationToken ct)
    {
        // No EndOfStream check: it is a synchronous read that blocks until data or exit.
        var output = _pullOutput ?? new TalkBuddyOnline.Services.OllamaPullOutput();
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            var (log, progress) = output.Read(line);
            if (progress is { } p) lock (_progressGate) _latestProgress = p;
            if (log is not null) Dispatcher.UIThread.Post(() => AppendLog(log));
        }
    }

    /// <summary>The newest progress the readers saw, on the bar (a few times a second, from a timer).</summary>
    private void ShowPullProgress()
    {
        TalkBuddyOnline.Services.OllamaPullOutput.Progress? latest;
        lock (_progressGate) latest = _latestProgress;
        if (latest is not { } p) return;
        PullProgress.Value = p.Percent;
        PullProgressText.Text = p.Text;
    }

    private void AppendLog(string line)
    {
        LogText.Text += line + "\n";
        // Scroll to bottom
        LogScroll.Offset = new Vector(LogScroll.Offset.X, double.MaxValue);
    }

    private void RestoreDownloadButtons()
    {
        foreach (var (_, btn) in _dlBtns)
            if (btn.Content?.ToString() != "Installed")
                btn.IsEnabled = true;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void CancelPullBtn_Click(object? sender, RoutedEventArgs e)
        => _pullCts?.Cancel();

    private void SetStatus(string text) => StatusLabel.Text = text;

    private void SetDot(Ellipse dot, string state)
    {
        // The theme's status colours (Hearth: soft green, amber and red, as in the starter list)
        var key = state switch { "ok" => "StatusOk", "bad" => "StatusBad", _ => "StatusWait" };
        if (this.TryFindResource(key, ActualThemeVariant, out var brush) && brush is IBrush b) dot.Fill = b;
    }
}

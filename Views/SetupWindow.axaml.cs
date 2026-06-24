using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

public partial class SetupWindow : Window
{
    private readonly AppSettings _settings;

    private int  _ggufCount;
    private int  _imageModelCount;
    private bool _ollamaRunning;
    private bool _toolsReady;

    private static readonly Avalonia.Media.SolidColorBrush BrushOk       = new(Avalonia.Media.Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly Avalonia.Media.SolidColorBrush BrushWarn      = new(Avalonia.Media.Color.FromRgb(0xFF, 0xB3, 0x00));
    private static readonly Avalonia.Media.SolidColorBrush BrushError     = new(Avalonia.Media.Color.FromRgb(0xF4, 0x43, 0x36));
    private static readonly Avalonia.Media.SolidColorBrush BrushChecking  = new(Avalonia.Media.Color.FromRgb(0x5B, 0x9C, 0xF6));
    private static readonly Avalonia.Media.SolidColorBrush BrushText      = new(Avalonia.Media.Color.FromRgb(0x6B, 0x7F, 0xA3));

    public SetupWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
    }

    private async void Window_Loaded(object? sender, EventArgs e)
        => await RunAllChecksAsync();

    // ── Orchestration ─────────────────────────────────────────────────────────

    private async Task RunAllChecksAsync()
    {
        SetChecking();
        FooterNote.Text = "Scanning…";
        _ggufCount       = 0;
        _imageModelCount = 0;
        _ollamaRunning   = false;
        _toolsReady      = false;

        await Task.WhenAll(
            CheckGgufModelsAsync(),
            CheckOllamaAsync(),
            CheckImageModelsAsync(),
            CheckAgentToolsAsync()
        );

        FooterNote.Text = $"Last checked {DateTime.Now:HH:mm:ss}";
        UpdateChecklist();
    }

    private void SetChecking()
    {
        foreach (var (card, status) in Cards())
        {
            card.BorderBrush  = BrushChecking;
            status.Text       = "Checking…";
            status.Foreground = BrushText;
        }
        ModelsBtn.IsVisible      = true;
        OllamaBtn.IsVisible      = false;
        ImageModelsBtn.IsVisible = false;
        ToolsBtn.IsVisible       = true;
    }

    // ── Checks (no network — all local file/process checks) ───────────────────

    private Task CheckGgufModelsAsync() => Task.Run(() =>
    {
        var folder = _settings.ModelsFolder;
        var exists = Directory.Exists(folder);
        var count  = exists
            ? Directory.GetFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly)
                       .Count(f => !Path.GetFileName(f).StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase))
            : 0;

        _ggufCount = count;
        var shortPath = Truncate(folder, 48);

        Dispatcher.UIThread.Post(() =>
        {
            ModelsFolderLabel.Text = $"Folder: {shortPath}";

            if (!exists || string.IsNullOrWhiteSpace(folder))
                SetCard(ModelsCard, ModelsStatus, BrushError,
                    "Models folder not configured — go to Settings → Models Folder.");
            else if (count == 0)
                SetCard(ModelsCard, ModelsStatus, BrushWarn,
                    "No .gguf models found. Download a model and place it in this folder.");
            else
                SetCard(ModelsCard, ModelsStatus, BrushOk,
                    $"{count} model{(count == 1 ? "" : "s")} found and ready.");
        });
    });

    private Task CheckOllamaAsync() => Task.Run(() =>
    {
        // Check install via known path — no HTTP ping needed
        var exePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        var installed = File.Exists(exePath);

        // Check running via process list — no network call
        var running = Process.GetProcessesByName("ollama").Length > 0;
        _ollamaRunning = running;

        Dispatcher.UIThread.Post(() =>
        {
            if (running)
            {
                SetCard(OllamaCard, OllamaStatus, BrushOk,
                    "Ollama is running. You can use it as your chat backend in Settings → External Server.");
                OllamaBtn.IsVisible = false;
            }
            else if (installed)
            {
                SetCard(OllamaCard, OllamaStatus, BrushWarn,
                    "Ollama is installed but not running. Start it from the system tray, or click Start.");
                OllamaBtn.Content   = "Start Ollama";
                OllamaBtn.Tag       = "start";
                OllamaBtn.IsVisible = true;
            }
            else
            {
                SetCard(OllamaCard, OllamaStatus, BrushText,
                    "Not installed — this is optional. Only needed if you want to use Ollama as your chat backend.");
                OllamaBtn.Content   = "Get Ollama";
                OllamaBtn.Tag       = "download";
                OllamaBtn.IsVisible = true;
            }
        });
    });

    private Task CheckImageModelsAsync() => Task.Run(() =>
    {
        var folder = _settings.ImageModelsFolder;
        var exists = Directory.Exists(folder);
        var count  = exists
            ? new[] { "*.safetensors", "*.ckpt" }
                .Sum(ext => Directory.GetFiles(folder, ext, SearchOption.TopDirectoryOnly).Length)
            : 0;

        _imageModelCount = count;
        var shortPath = Truncate(folder, 48);

        Dispatcher.UIThread.Post(() =>
        {
            ImageModelsFolderLabel.Text = $"Folder: {shortPath}";

            if (!exists || string.IsNullOrWhiteSpace(folder))
            {
                SetCard(ImageModelsCard, ImageModelsStatus, BrushText,
                    "Image Models folder not configured — optional. Set it in Settings → Image Generation if you want to use Image Studio.");
                ImageModelsBtn.IsVisible = false;
            }
            else if (count == 0)
            {
                SetCard(ImageModelsCard, ImageModelsStatus, BrushWarn,
                    "No image models found (.safetensors or .ckpt). Download one and place it in this folder.");
                ImageModelsBtn.IsVisible = true;
            }
            else
            {
                SetCard(ImageModelsCard, ImageModelsStatus, BrushOk,
                    $"{count} image model{(count == 1 ? "" : "s")} found — Image Studio is ready.");
                ImageModelsBtn.IsVisible = true;
            }
        });
    });

    private Task CheckAgentToolsAsync() => Task.Run(() =>
    {
        var enabled   = _settings.ToolsEnabled;
        var workspace = _settings.WorkspaceFolder;
        var backend   = _settings.BackendType;
        var backendOk = backend == BackendType.Ollama || backend == BackendType.LlamaCpp;
        var wsExists  = !string.IsNullOrWhiteSpace(workspace) && Directory.Exists(workspace);

        _toolsReady = enabled && backendOk && wsExists;
        var shortWs = Truncate(workspace, 48);

        Dispatcher.UIThread.Post(() =>
        {
            ToolsWorkspaceLabel.Text = $"Workspace: {shortWs}";

            if (!backendOk)
            {
                SetCard(ToolsCard, ToolsStatus, BrushText,
                    $"Agent Tools require Ollama or llama.cpp — current backend is {backend}. Switch in Settings → External Server.");
            }
            else if (!enabled)
            {
                SetCard(ToolsCard, ToolsStatus, BrushText,
                    "Agent Tools are disabled. Enable them in Settings → Agent Tools.");
            }
            else if (!wsExists)
            {
                SetCard(ToolsCard, ToolsStatus, BrushWarn,
                    "Workspace folder not set or doesn't exist. Set one in Settings → Agent Tools.");
            }
            else
            {
                SetCard(ToolsCard, ToolsStatus, BrushOk,
                    $"Ready — tools enabled, workspace set, using {backend}.");
            }
        });
    });

    // ── Getting Started checklist ─────────────────────────────────────────────

    private void UpdateChecklist()
    {
        var chatReady  = _ggufCount > 0 || _ollamaRunning;
        var imageReady = _imageModelCount > 0;

        if (chatReady)
        {
            ChatModelIcon.Text        = "✅";
            ChatModelLabel.Foreground = BrushOk;
            ChatModelLabel.Text       = _ggufCount > 0
                ? $"Chat model ready — {_ggufCount} GGUF model{(_ggufCount == 1 ? "" : "s")} found"
                : "Chat model ready — Ollama is running";
            ChatModelSub.IsVisible    = false;
        }

        if (imageReady)
        {
            ImageGenIcon.Text         = "✅";
            ImageGenIcon.Foreground   = Avalonia.Media.Brushes.White;
            ImageGenLabel.Foreground  = BrushOk;
            ImageGenLabel.Text        = $"Image Studio ready — {_imageModelCount} image model{(_imageModelCount == 1 ? "" : "s")} found";
            ImageGenSub.IsVisible     = false;
        }
    }

    // ── Button handlers ───────────────────────────────────────────────────────

    private void ModelsBtn_Click(object? sender, RoutedEventArgs e)
        => OpenFolder(_settings.ModelsFolder);

    private void ImageModelsBtn_Click(object? sender, RoutedEventArgs e)
        => OpenFolder(_settings.ImageModelsFolder);

    private void OllamaBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (OllamaBtn.Tag as string == "start")
        {
            try
            {
                var exePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "Ollama", "ollama.exe");
                Process.Start(new ProcessStartInfo
                {
                    FileName        = exePath,
                    Arguments       = "serve",
                    UseShellExecute = false,
                    CreateNoWindow  = true
                });
                OllamaStatus.Text       = "Starting Ollama… click Re-check All in a moment.";
                OllamaBtn.IsEnabled     = false;
            }
            catch (Exception ex)
            {
                OllamaStatus.Text = $"Could not start Ollama: {ex.Message}";
            }
        }
        else
        {
            // Opens in the user's default browser — TalkBuddy makes no HTTP request
            OpenUrl("https://ollama.com/download");
        }
    }

    private async void ToolsBtn_Click(object? sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_settings);
        await win.ShowDialog<bool?>(this);
        // Re-check after settings might have changed
        await RunAllChecksAsync();
    }

    private void RecheckBtn_Click(object? sender, RoutedEventArgs e)
        => _ = RunAllChecksAsync();

    private void CloseBtn_Click(object? sender, RoutedEventArgs e)
        => Close();

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static void SetCard(Border card, TextBlock status, Avalonia.Media.SolidColorBrush color, string text)
    {
        card.BorderBrush  = color;
        status.Text       = text;
        status.Foreground = BrushText;
    }

    private static void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch { }
    }

    private static string Truncate(string path, int max)
        => string.IsNullOrEmpty(path) ? "(not set)"
         : path.Length > max          ? "…" + path[^(max - 1)..]
         : path;

    private IEnumerable<(Border card, TextBlock status)> Cards() =>
    [
        (ModelsCard,      ModelsStatus),
        (OllamaCard,      OllamaStatus),
        (ToolsCard,       ToolsStatus),
        (ImageModelsCard, ImageModelsStatus),
    ];
}

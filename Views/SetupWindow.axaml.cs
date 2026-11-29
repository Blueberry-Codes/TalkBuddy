using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Services;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

public partial class SetupWindow : Window
{
    private readonly AppSettings _settings;

    private int  _ggufCount;
    private int  _imageModelCount;
    private bool _ollamaRunning;
    private bool _toolsReady;

    private static readonly Avalonia.Media.SolidColorBrush BrushOk       = new(Avalonia.Media.Color.FromRgb(0x7F, 0xC8, 0x8C));
    private static readonly Avalonia.Media.SolidColorBrush BrushWarn      = new(Avalonia.Media.Color.FromRgb(0xE8, 0xB5, 0x4A));
    private static readonly Avalonia.Media.SolidColorBrush BrushError     = new(Avalonia.Media.Color.FromRgb(0xE5, 0x73, 0x5F));
    private static readonly Avalonia.Media.SolidColorBrush BrushChecking  = new(Avalonia.Media.Color.FromRgb(0x5B, 0x9C, 0xF6));
    private static readonly Avalonia.Media.SolidColorBrush BrushText      = new(Avalonia.Media.Color.FromRgb(0xCF, 0xC6, 0xB8));

    public SetupWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
    }

    private async void Window_Loaded(object? sender, EventArgs e)
    {
        try { await RunAllChecksAsync(); }
        catch (Exception ex) { FooterNote.Text = "The check couldn't finish: " + ex.Message; }   // a folder on a missing drive, say
    }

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

    // ── Checks (no network: all local file/process checks) ───────────────────

    private Task CheckGgufModelsAsync() => Task.Run(() =>
    {
        var folder = _settings.ModelsFolder;
        var exists = ModelFolders.All(_settings).Any(Directory.Exists);
        var count  = ModelFolders.FindModels(_settings).Count;

        _ggufCount = count;
        var shortPath = Truncate(folder, 48);

        Dispatcher.UIThread.Post(() =>
        {
            ModelsFolderLabel.Text = $"Folder: {shortPath}";

            if (!exists || string.IsNullOrWhiteSpace(folder))
                SetCard(ModelsCard, ModelsStatus, BrushError,
                    "No models folder yet. Choose one in Settings, under Chat.");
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
        // Check install via known path; no HTTP ping needed
        var exePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        var installed = File.Exists(exePath);

        // Check running via process list; no network call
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
                    "Not installed. That's fine: it's only needed if you want to chat through Ollama.");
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
                    "No picture models folder yet (optional). Set one in Settings, under Pictures.");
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
                    $"{count} image model{(count == 1 ? "" : "s")} found. Pictures is ready.");
                ImageModelsBtn.IsVisible = true;
            }
        });
    });

    private Task CheckAgentToolsAsync() => Task.Run(() =>
    {
        var enabled   = _settings.ToolsEnabled;
        var workspace = _settings.WorkspaceFolder;
        var backend   = _settings.BackendType;
        // All three backends support tools: Ollama/llama.cpp via AgentRunner, LLamaSharp via GbnfAgentRunner
        var wsExists  = !string.IsNullOrWhiteSpace(workspace) && Directory.Exists(workspace);

        _toolsReady = enabled && wsExists;
        var shortWs = Truncate(workspace, 48);

        Dispatcher.UIThread.Post(() =>
        {
            ToolsWorkspaceLabel.Text = $"Workspace: {shortWs}";

            if (!enabled)
            {
                SetCard(ToolsCard, ToolsStatus, BrushText,
                    "Agent Tools are disabled. Turn on \"Allow tools\" in Settings, Tools.");
            }
            else if (!wsExists)
            {
                SetCard(ToolsCard, ToolsStatus, BrushWarn,
                    "Workspace folder not set or doesn't exist. Choose one in Settings, Tools.");
            }
            else
            {
                SetCard(ToolsCard, ToolsStatus, BrushOk,
                    $"Ready: Tools are on, the workspace is set, using {backend}.");
            }
        });
    });

    // ── Getting Started checklist ─────────────────────────────────────────────

    /// <summary>Turns a checklist step's empty circle into a green tick.</summary>
    private void ShowDone(TalkBuddy.Controls.HearthIcon icon)
    {
        icon.Data = this.FindResource("IconCheck") as Avalonia.Media.Geometry;
        icon.StrokeWidth = 2;
        icon.SetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty, BrushOk);
    }

    private void UpdateChecklist()
    {
        var chatReady  = _ggufCount > 0 || _ollamaRunning;
        var imageReady = _imageModelCount > 0;

        if (chatReady)
        {
            ShowDone(ChatModelIcon);
            ChatModelLabel.Foreground = BrushOk;
            ChatModelLabel.Text       = _ggufCount > 0
                ? $"Chat model ready: {_ggufCount} model{(_ggufCount == 1 ? "" : "s")} found"
                : "Chat model ready: Ollama is running";
            ChatModelSub.IsVisible    = false;
        }

        if (imageReady)
        {
            ShowDone(ImageGenIcon);
            ImageGenLabel.Foreground  = BrushOk;
            ImageGenLabel.Text        = $"Pictures ready: {_imageModelCount} picture model{(_imageModelCount == 1 ? "" : "s")} found";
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
            // Opens in the user's default browser; TalkBuddy makes no HTTP request
            OpenUrl("https://ollama.com/download");
        }
    }

    /// <summary>
    /// Set by the main window so "Open Settings" brings up the one shared Settings window on its
    /// Tools section (the main window re-runs these checks after a save). Without it, this window
    /// opens its own Settings and re-checks when that closes.
    /// </summary>
    public Action<string>? OpenSettingsRequested { get; set; }

    /// <summary>Runs every check again (after Settings were saved).</summary>
    public void Recheck() => _ = RunAllChecksAsync();

    private void ToolsBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (OpenSettingsRequested is { } open) { open("ToolsSection"); return; }
        var win = new SettingsWindow(_settings);
        win.ShowSection("ToolsSection");
        win.Closed += (_, _) => Recheck();
        Helpers.ToolWindows.Show(win, this);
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

using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddyOnline.Models;
using TalkBuddyOnline.Services;

namespace TalkBuddyOnline.Views;

/// <summary>
/// "Get started": install the built-in engine, then download one starter model into TalkBuddy's
/// models folder (TalkBuddy watches that folder and offers the model as soon as it lands).
/// </summary>
public partial class StarterWindow : Window
{
    /// <summary>
    /// The starter models. Each one is MIT or Apache-2.0 licensed, not gated, and checked to exist on
    /// Hugging Face (2026-11-24). Approved by TalkBuddy's owner on 2026-11-25.
    /// </summary>
    public sealed record StarterModel(string Name, string Blurb, string Repo, string File, double SizeGb, string License, string Params);

    public static readonly IReadOnlyList<StarterModel> Models =
    [
        new("Qwen3 4B Instruct", "Quick and friendly. A good first model for any computer.",
            "unsloth/Qwen3-4B-Instruct-2507-GGUF", "Qwen3-4B-Instruct-2507-Q4_K_M.gguf", 2.50, "Apache-2.0", "4B"),
        new("Phi-4 mini", "Small and thoughtful; good at explaining things step by step.",
            "unsloth/Phi-4-mini-instruct-GGUF", "Phi-4-mini-instruct-Q4_K_M.gguf", 2.49, "MIT", "3.8B"),
        new("Mistral 7B Instruct", "A well-rounded conversation partner.",
            "bartowski/Mistral-7B-Instruct-v0.3-GGUF", "Mistral-7B-Instruct-v0.3-Q4_K_M.gguf", 4.37, "Apache-2.0", "7B"),
        new("Granite 3.3 8B", "Careful and clear; good for writing help and summaries.",
            "ibm-granite/granite-3.3-8b-instruct-GGUF", "granite-3.3-8b-instruct-Q4_K_M.gguf", 4.94, "Apache-2.0", "8B"),
        new("Qwen3 8B", "Thinks before it answers. A strong all-rounder.",
            "unsloth/Qwen3-8B-GGUF", "Qwen3-8B-Q4_K_M.gguf", 5.03, "Apache-2.0", "8B"),
        new("Qwen3 14B", "The deepest thinker here. Best with a graphics card of 12 GB or more.",
            "unsloth/Qwen3-14B-GGUF", "Qwen3-14B-Q4_K_M.gguf", 9.00, "Apache-2.0", "14B"),
    ];

    private readonly SharedSettings _settings = SharedSettings.Load();
    private CancellationTokenSource? _installCts;

    /// <summary>What the starter list rates models against; null until the background look is done.</summary>
    private sealed record Computer(string? GpuName, long Vram, long Ram, int Threads);
    private Computer? _computer;

    public StarterWindow()
    {
        InitializeComponent();
        StarterOrb.Animate = true;
        FolderNote.Text = $"Models are saved in {_settings.ModelsFolder}. TalkBuddy notices them by itself.";
        RefreshEngine();
        // nvidia-smi and the registry can take a moment (nvidia-smi gives up after 5 s), so look in the background.
        _ = Task.Run(LookAtComputer).ContinueWith(t => Dispatcher.UIThread.Post(() => { _computer = t.Result; BuildList(); }),
            TaskContinuationOptions.OnlyOnRanToCompletion);
        BuildList();
    }

    // ── Engine ──────────────────────────────────────────────────────────────

    private void RefreshEngine()
    {
        var exe = EngineInstaller.Installed();
        if (exe is not null)
        {
            EngineStatus.Text = $"Installed ({Path.GetFileName(Path.GetDirectoryName(exe))}). You can check for a newer one any time.";
            InstallEngineText.Text = "Check for a newer engine";
            InstallEngineBtn.Theme = (Avalonia.Styling.ControlTheme?)this.FindResource("HearthPill");
        }
        else
        {
            EngineStatus.Text = "Runs models on this computer. About 250 to 650 MB, depending on your graphics card.";
            InstallEngineText.Text = "Install the engine";
            InstallEngineBtn.Theme = (Avalonia.Styling.ControlTheme?)this.FindResource("HearthAccent");
        }
    }

    private async void InstallEngineBtn_Click(object? sender, RoutedEventArgs e)
    {
        InstallEngineBtn.IsEnabled = false;
        EngineProgress.IsVisible = true;
        EngineLog.IsVisible = true;
        _installCts = new CancellationTokenSource();
        var installer = new EngineInstaller();
        installer.Log += s => Dispatcher.UIThread.Post(() => EngineLog.Text = s);
        installer.Progress += p => Dispatcher.UIThread.Post(() => EngineProgress.Value = p);
        try
        {
            await installer.InstallAsync(_installCts.Token);
            RefreshEngine();
            EngineLog.Text = "The engine is ready. In TalkBuddy, Settings > Chat > Chat engine > Built-in engine uses it.";
        }
        catch (Exception ex)
        {
            EngineLog.Text = "The install didn't finish: " + ex.Message;
        }
        finally
        {
            EngineProgress.IsVisible = false;
            InstallEngineBtn.IsEnabled = true;
        }
    }

    // ── Starter models ──────────────────────────────────────────────────────

    /// <summary>
    /// The graphics card (any make: NVIDIA runs the CUDA engine, AMD and Intel the Vulkan one), total memory and
    /// processor threads, through the same detection TalkBuddy uses.
    /// </summary>
    private static Computer LookAtComputer()
    {
        TalkBuddy.Services.DiscreteGpu? card = null;
        try { card = TalkBuddy.Services.GpuInfo.DiscreteGpus.OrderByDescending(g => g.VramBytes).FirstOrDefault(); }
        catch { /* no card found is the same as no card */ }
        long ram = 0;
        try { ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch { }
        return new Computer(card?.Name, card?.VramBytes ?? 0, ram, Environment.ProcessorCount);
    }

    /// <summary>The drive models are saved on and its free space; (null, -1) when that can't be read.</summary>
    private (string? Drive, long Free) ModelsDrive()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.ModelsFolder)) return (null, -1);
            var root = Path.GetPathRoot(Path.GetFullPath(_settings.ModelsFolder));
            if (string.IsNullOrEmpty(root)) return (null, -1);
            var drive = new DriveInfo(root);
            return drive.IsReady ? (root, drive.AvailableFreeSpace) : (null, -1);
        }
        catch { return (null, -1); }
    }

    private bool AlreadyHave(StarterModel m) =>
        !string.IsNullOrWhiteSpace(_settings.ModelsFolder) && File.Exists(Path.Combine(_settings.ModelsFolder, m.File));

    private void BuildList()
    {
        StarterList.Children.Clear();
        var (drive, free) = ModelsDrive();   // read again each time: a download may just have used the space
        var pc = _computer;
        HardwareNote.Text = pc is null
            ? "Looking at this computer…"
            : StarterFit.Describe(pc.GpuName, pc.Vram, pc.Ram, pc.Threads, drive, free);

        var ratings = Models.Select(m => pc is null ? (StarterFit.Rating?)null
            : StarterFit.Rate(m.SizeGb, pc.Vram, pc.Ram, pc.Threads, free, AlreadyHave(m))).ToList();
        int best = pc is null ? -1 : StarterFit.Pick(Models.Select((m, i) => (m.SizeGb, ratings[i]!.Value)).ToList());

        for (int i = 0; i < Models.Count; i++)
        {
            var m = Models[i];
            var rating = ratings[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var left = new StackPanel { Spacing = 4 };
            var name = new TextBlock { Text = m.Name, FontSize = 16, FontWeight = FontWeight.SemiBold };
            name.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
            name.Bind(TextBlock.FontFamilyProperty, this.GetResourceObservable("SerifFont"));
            var blurb = new TextBlock { Text = m.Blurb, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            blurb.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextMuted"));
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 3, 0, 0) };
            chips.Children.Add(Chip(m.Params));
            chips.Children.Add(Chip($"{m.SizeGb:F1} GB"));
            chips.Children.Add(Chip(m.License));
            if (rating is { } r)
            {
                var c = Color.Parse(StarterFit.Color(r));
                chips.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 1),
                    Background = new SolidColorBrush(Color.FromArgb(0x24, c.R, c.G, c.B)),
                    Child = new TextBlock { Text = StarterFit.Text(r, free), FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(c) },
                });
            }
            if (i == best)
            {
                var pick = new TextBlock { Text = "Best for this computer", FontSize = 10.5, FontWeight = FontWeight.SemiBold };
                pick.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentFg"));
                var pickChip = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 1), Child = pick };
                pickChip.Bind(Border.BackgroundProperty, this.GetResourceObservable("AccentBg"));
                chips.Children.Add(pickChip);
            }
            left.Children.Add(name); left.Children.Add(blurb); left.Children.Add(chips);

            bool have = AlreadyHave(m);
            bool noRoom = rating == StarterFit.Rating.NoRoom;
            var btn = new Button
            {
                Theme = (Avalonia.Styling.ControlTheme?)this.FindResource("HearthPill"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), IsEnabled = !have && !noRoom,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 7,
                    Children =
                    {
                        new HearthIcon { Data = (Geometry?)this.FindResource(have ? "IconCheck" : "IconDownload"), Size = 14, StrokeWidth = 2 },
                        new TextBlock { Text = have ? "Downloaded" : "Download", FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            btn.Click += (_, _) =>
            {
                var url = $"https://huggingface.co/{m.Repo}/resolve/main/{m.File}";
                var win = ModelDownloaderWindow.Open(url);
                win.Closed += (_, _) => BuildList();
            };
            Grid.SetColumn(btn, 1);
            row.Children.Add(left); row.Children.Add(btn);
            var card = new Border
            {
                Padding = new Thickness(14, 12), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
                Child = row,
            };
            card.Bind(Border.BackgroundProperty, this.GetResourceObservable("InputBg"));
            card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("GlassEdge"));
            StarterList.Children.Add(card);
        }
    }

    private Border Chip(string text)
    {
        var b = new Border { Classes = { "chip" }, Child = new TextBlock { Text = text } };
        return b;
    }

    private void MoreToolsBtn_Click(object? sender, RoutedEventArgs e)
    {
        new MainWindow().Show();
    }
}

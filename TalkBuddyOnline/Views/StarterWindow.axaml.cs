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
    /// Hugging Face (2026-11-24). PROVISIONAL: TalkBuddy's owner approves the final list.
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
    private long _vramBytes;

    public StarterWindow()
    {
        InitializeComponent();
        StarterOrb.Animate = true;
        FolderNote.Text = $"Models are saved in {_settings.ModelsFolder}. TalkBuddy notices them by itself.";
        RefreshEngine();
        _ = Task.Run(() => _vramBytes = QueryVram()).ContinueWith(_ => Dispatcher.UIThread.Post(BuildList));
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

    private static long QueryVram()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=memory.total --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi);
            var text = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(4000);
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                       .Select(l => long.TryParse(l.Trim(), out var mb) ? mb * 1024 * 1024 : 0).DefaultIfEmpty(0).Max();
        }
        catch { return 0; }
    }

    private (string Text, string Color) Fit(StarterModel m)
    {
        if (_vramBytes <= 0) return ("Runs on the processor", "#E8B54A");
        double need = m.SizeGb * 1e9 * 1.2;
        return need <= _vramBytes ? ("Fits your graphics card", "#7FC88C")
             : need <= _vramBytes * 1.6 ? ("Partly on the processor", "#E8B54A")
             : ("Slow on this computer", "#E5735F");
    }

    private bool AlreadyHave(StarterModel m) =>
        !string.IsNullOrWhiteSpace(_settings.ModelsFolder) && File.Exists(Path.Combine(_settings.ModelsFolder, m.File));

    private void BuildList()
    {
        StarterList.Children.Clear();
        foreach (var m in Models)
        {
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
            var (fitText, fitColor) = Fit(m);
            var c = Color.Parse(fitColor);
            var fit = new Border
            {
                CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 1),
                Background = new SolidColorBrush(Color.FromArgb(0x24, c.R, c.G, c.B)),
                Child = new TextBlock { Text = fitText, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(c) },
            };
            chips.Children.Add(fit);
            left.Children.Add(name); left.Children.Add(blurb); left.Children.Add(chips);

            bool have = AlreadyHave(m);
            var btn = new Button
            {
                Theme = (Avalonia.Styling.ControlTheme?)this.FindResource("HearthPill"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), IsEnabled = !have,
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
            btn.Click += async (_, _) =>
            {
                var url = $"https://huggingface.co/{m.Repo}/resolve/main/{m.File}";
                var win = new ModelDownloaderWindow(url);
                await win.ShowDialog<bool?>(this);
                BuildList();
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

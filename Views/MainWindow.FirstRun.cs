using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TalkBuddy.Backends;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// First run and "no model yet": the empty page offers three plain choices instead of a dead end.
//  - Get a model for me: opens the online helper (TalkBuddyOnline) at its starter list. TalkBuddy
//    itself never touches the network; it only starts the other program, like the Online helper menu.
//  - I already have a model file: pick a .gguf; its folder joins the places TalkBuddy looks.
//  - Not now: hides the card for this session.
// The model folders are watched (local disk only), so a model that finishes downloading in the
// helper shows up here on its own and can be started with one click.
public partial class MainWindow
{
    private readonly List<FileSystemWatcher> _modelWatchers = new();
    private DispatcherTimer? _modelScanDebounce;
    private bool _noModelDismissed;
    private string? _readyModelId;

    private bool CompanionAvailable =>
        CompanionStandIn is not null || (!_settings.OfflineMode && File.Exists(CompanionPath));

    /// <summary>Checks set this to stand in for the online helper, which a check never starts for real; it gets the arguments.</summary>
    internal Func<string[], bool>? CompanionStandIn { get; set; }

    private static string CompanionPath =>
        Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "TalkBuddyOnline.exe");

    /// <summary>Starts the online helper (optionally straight to one of its pages). No IPC, no sockets.</summary>
    private bool LaunchCompanion(params string[] args)
    {
        if (CompanionStandIn is { } standIn) return standIn(args);
        if (!File.Exists(CompanionPath))
        {
            SetStatus("The online helper isn't installed. The full TalkBuddy package includes it.");
            return false;
        }
        var psi = new ProcessStartInfo(CompanionPath) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);   // quoted safely, whatever a model is called
        Process.Start(psi);
        return true;
    }

    /// <summary>
    /// Opens the online helper with helper files ready to download: each id is one file its catalog knows
    /// (<see cref="PartDetective.DownloadIds"/>), <paramref name="forModel"/> says what they're for.
    /// The Lightbox and Video Studio only get this when online features are on.
    /// </summary>
    private void GetHelperFiles(IReadOnlyList<string> ids, string forModel)
    {
        if (!CompanionAvailable || ids.Count == 0) return;
        var args = new List<string> { "--get", string.Join(",", ids) };
        if (!string.IsNullOrWhiteSpace(forModel)) { args.Add("--for"); args.Add(forModel); }
        LaunchCompanion([.. args]);
    }

    // ── The card ────────────────────────────────────────────────────────────

    /// <summary>Shows the "no model yet" card when nothing is found (local backends only).</summary>
    private void UpdateNoModelCard()
    {
        bool local = _backend is ILocalModelBackend or LlamaCppBackend;
        bool noModels = _models.Models.Count == 0 && local;
        bool show = (noModels && !_noModelDismissed) || _readyModelId is not null;
        NoModelCard.IsVisible = show;
        SuggestionList.IsVisible = !show;
        if (!show) return;

        bool ready = _readyModelId is not null;
        NoModelChoices.IsVisible = !ready;
        ModelReadyPanel.IsVisible = ready;
        if (ready)
        {
            var model = _models.Models.FirstOrDefault(m => m.Id == _readyModelId);
            ModelReadyName.Text = model?.DisplayName ?? Path.GetFileNameWithoutExtension(_readyModelId!);
        }
        GetModelBtn.IsVisible = CompanionAvailable;
        GetModelNote.IsVisible = CompanionAvailable;
    }

    private void GetModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!LaunchCompanion("--starter")) return;
        ModelFolders.EnsureMainFolder(_settings);
        WatchModelFolders();
        ShowToast("The online helper is open. I'll notice your model when it arrives.", "IconGlobe");
    }

    private async void HaveModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a chat model file",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Chat models (.gguf)") { Patterns = ["*.gguf"] }],
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;
        if (ModelFolders.IsProjector(path))
        {
            ShowToast("That file is a picture reader (mmproj), not a chat model. Pick the main .gguf file.", "IconInfo");
            return;
        }
        if (ModelFolders.IncludeFolderOf(_settings, path)) _saveSettings();
        WatchModelFolders();
        await RefreshModelsAsync();
        var model = _models.Models.FirstOrDefault(m => string.Equals(m.Id, path, StringComparison.OrdinalIgnoreCase))
                    ?? _models.Models.FirstOrDefault(m => m.Id.EndsWith(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
        if (model is not null) await ChooseModelAsync(model);
    }

    private void NotNowBtn_Click(object? sender, RoutedEventArgs e)
    {
        _noModelDismissed = true;
        UpdateNoModelCard();
    }

    private async void StartReadyModelBtn_Click(object? sender, RoutedEventArgs e)
    {
        var id = _readyModelId;
        _readyModelId = null;
        UpdateNoModelCard();
        await PreferEngineForNewcomerAsync();
        var model = _models.Models.FirstOrDefault(m => m.Id == id);
        if (model is not null) await ChooseModelAsync(model);
    }

    /// <summary>
    /// Someone who came in through "Get a model for me" now has the built-in engine too: use it for
    /// them, unless they've already picked an engine in Settings.
    /// </summary>
    private async Task PreferEngineForNewcomerAsync()
    {
        if (_settings.EngineChoiceMade || _settings.BackendType != BackendType.LLamaSharp) return;
        if (EngineHost.FindServer() is null) return;
        _settings.BackendType = BackendType.BuiltIn;
        _saveSettings();
        ReplaceBackend();
        await RefreshModelsAsync();
        ShowToast("Using the built-in engine. You can change this in Settings, under Chat.", "IconEngine");
    }

    /// <summary>Makes a model the active one and loads it (the same path the model picker uses).</summary>
    private async Task ChooseModelAsync(ModelInfo model)
    {
        if (!ModelIsFree) { SetStatus("The model is busy right now. Try again once the current reply or image finishes."); return; }
        _models.SetActive(model);
        SetModelDisplay(model);
        if (_backend is ILocalModelBackend)
            await LoadModelAsync(model, preserveConversation: true);
        else
        {
            _settings.OllamaModel = model.Id;
            _saveSettings();
            UpdateStatus();
        }
    }

    // ── Watching the model folders ──────────────────────────────────────────

    private void WatchModelFolders()
    {
        foreach (var w in _modelWatchers) w.Dispose();
        _modelWatchers.Clear();
        foreach (var folder in ModelFolders.All(_settings).Where(Directory.Exists))
        {
            try
            {
                var w = new FileSystemWatcher(folder, "*.gguf")
                {
                    NotifyFilter = NotifyFilters.FileName,
                    IncludeSubdirectories = false,
                };
                // The helper downloads to "name.gguf.part" and renames when finished, so a finished
                // model arrives as a rename (or a plain create when copied in by hand).
                w.Created += (_, ev) => OnModelFileArrived(ev.FullPath);
                w.Renamed += (_, ev) => OnModelFileArrived(ev.FullPath);
                w.EnableRaisingEvents = true;
                _modelWatchers.Add(w);
            }
            catch { /* a folder we can't watch just won't announce new files */ }
        }
    }

    private void OnModelFileArrived(string path)
    {
        if (!path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || ModelFolders.IsProjector(path)) return;
        Dispatcher.UIThread.Post(() =>
        {
            // Wait for a quiet second: a big copy fires several events.
            _modelScanDebounce?.Stop();
            _modelScanDebounce = new DispatcherTimer(TimeSpan.FromSeconds(1.2), DispatcherPriority.Background, async (s, _) =>
            {
                ((DispatcherTimer)s!).Stop();
                await RefreshModelsAsync();
                var name = Path.GetFileNameWithoutExtension(path);
                if (!_modelLoaded || _models.Active is null)
                {
                    _readyModelId = _models.Models.FirstOrDefault(m => string.Equals(m.Id, path, StringComparison.OrdinalIgnoreCase))?.Id;
                    UpdateNoModelCard();
                }
                ShowToast($"New model found: {name}", "IconSparkle");
            });
            _modelScanDebounce.Start();
        });
    }

    // ── Toast ───────────────────────────────────────────────────────────────

    private DispatcherTimer? _toastTimer;

    /// <summary>A small glass note near the top that confirms something and fades away.</summary>
    /// <summary>
    /// A short note at the top of the chat. With <paramref name="actionText"/> it carries a button that runs
    /// <paramref name="action"/> and stays longer (and while the pointer is on it), so there's time to press it.
    /// </summary>
    private void ShowToast(string text, string iconKey = "IconCheck", string? actionText = null, Action? action = null)
    {
        ToastText.Text = text;
        _toastAction = action;
        ToastActionBtn.Content = actionText;
        ToastActionBtn.IsVisible = action is not null && actionText is not null;
        Toast.IsHitTestVisible = ToastActionBtn.IsVisible;
        ToastIcon.Data = this.FindResource(iconKey) as Geometry;
        if (Motion.Enabled && Toast.Transitions is null)
            Toast.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(320) }];
        Toast.Opacity = 1;
        bool wasVisible = Toast.IsVisible;
        Toast.IsVisible = true;
        if (!wasVisible) _ = Motion.Rise(Toast, 8, 300);

        _toastTimer?.Stop();
        int shown = ++_toastShown;
        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(ToastActionBtn.IsVisible ? 12 : 3.6), DispatcherPriority.Background, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            if (Toast.IsPointerOver) { DispatcherTimer.RunOnce(() => HideToastLater(shown), TimeSpan.FromSeconds(1)); return; }
            Toast.Opacity = 0;
            DispatcherTimer.RunOnce(() => { if (Toast.Opacity == 0) Toast.IsVisible = false; },
                TimeSpan.FromMilliseconds(Motion.Enabled ? 340 : 0));
        });
        _toastTimer.Start();
    }

    private Action? _toastAction;
    private int _toastShown;   // counts toasts, so an older one's late hiding can't hide a newer one

    /// <summary>Hides the toast once the pointer has left it (checked again every second), unless another has replaced it.</summary>
    private void HideToastLater(int shown)
    {
        if (shown != _toastShown || !Toast.IsVisible || Toast.Opacity == 0) return;
        if (Toast.IsPointerOver) { DispatcherTimer.RunOnce(() => HideToastLater(shown), TimeSpan.FromSeconds(1)); return; }
        Toast.Opacity = 0;
        DispatcherTimer.RunOnce(() => { if (Toast.Opacity == 0) Toast.IsVisible = false; }, TimeSpan.FromMilliseconds(Motion.Enabled ? 340 : 0));
    }

    private void ToastActionBtn_Click(object? sender, RoutedEventArgs e)
    {
        var action = _toastAction;
        _toastAction = null;
        ToastActionBtn.IsVisible = false;
        Toast.IsHitTestVisible = false;
        Toast.Opacity = 0;
        DispatcherTimer.RunOnce(() => { if (Toast.Opacity == 0) Toast.IsVisible = false; }, TimeSpan.FromMilliseconds(Motion.Enabled ? 340 : 0));
        action?.Invoke();
    }
}

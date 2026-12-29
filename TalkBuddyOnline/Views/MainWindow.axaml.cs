using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddyOnline.Models;

namespace TalkBuddyOnline.Views;

public partial class MainWindow : Window
{
    private SharedSettings _settings;

    public MainWindow(string? pictureEngineFor = null)
    {
        InitializeComponent();
        _settings = SharedSettings.Load();
        if (pictureEngineFor is not null)
        {
            PictureEngineReason.IsVisible = true;
            PictureEngineReason.Text = pictureEngineFor.Length == 0
                ? "TalkBuddy asked about the picture engine. Press Check for newer when you want one. Nothing downloads until then."
                : $"{pictureEngineFor} needs a newer picture engine than the one TalkBuddy is using. Press Check for newer when you want one. Nothing downloads until then.";
            Opened += (_, _) => PictureEngineCard.BringIntoView();
        }

        var appData      = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var settingsPath = Path.Combine(appData, "TalkBuddy", "settings.json");
        SettingsPathLabel.Text = settingsPath;
        ModelsFolderLabel.Text = $"Saving to {_settings.ModelsFolder}";
        RefreshPictureEngine();
        RefreshClassicRuntime();
        RefreshVoice();
        _ = CheckForUpdateAsync();

        Activated += (_, _) =>
        {
            var s = SharedSettings.Load();
            App.ApplyTheme(s.ThemeName);
        };
    }

    private void StarterBtn_Click(object? sender, RoutedEventArgs e) => new StarterWindow().Show();

    // Tool windows are ordinary windows, not dialogs: a dialog locks the hub until it closes, and a
    // download can take a long while. Each tool opens once; asking again brings it to the front.
    private readonly Dictionary<string, Window> _tools = new();

    private void ShowTool(string key, Func<Window> make)
    {
        if (_tools.TryGetValue(key, out var open) && open.IsVisible)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var win = make();
        win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.Closed += (_, _) => _tools.Remove(key);
        _tools[key] = win;
        win.Show();
    }

    private void ModelDownloaderBtn_Click(object? sender, RoutedEventArgs e) =>
        ModelDownloaderWindow.Open();

    private void BrowseModelsBtn_Click(object? sender, RoutedEventArgs e) =>
        ShowTool("browser", () => new ModelBrowserWindow());

    private void OllamaSetupBtn_Click(object? sender, RoutedEventArgs e) =>
        ShowTool("ollama", () => new OllamaSetupWindow());

    // ── Picture engine ──────────────────────────────────────────────────────

    private void RefreshPictureEngine()
    {
        var exe = Services.EngineInstaller.InstalledPictureEngine();
        PictureEngineStatus.Text = exe is not null
            ? $"Installed ({Path.GetFileName(Path.GetDirectoryName(exe))}). TalkBuddy makes pictures and video with it in its own program, so a model that's too big can't crash TalkBuddy. Check for a newer one any time."
            : "Makes pictures and video in its own program, so a model that's too big can't crash TalkBuddy. About 1 GB with an NVIDIA card, 30 MB otherwise.";
        PictureEngineBtn.Content = exe is not null ? "Check for newer" : "Install";
        if (exe is not null)
            _ = System.Threading.Tasks.Task.Run(() => TalkBuddy.Services.EngineHelp.PictureEngineTakesKey(exe)).ContinueWith(t =>
            {
                if (t.Result || Services.EngineInstaller.InstalledPictureEngine() != exe) return;
                PictureEngineStatus.Text += " This build runs without a key, so other programs on this computer could use it while it paints; "
                    + "newer builds give TalkBuddy a key of its own. Check for newer to get one.";
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async void PictureEngineBtn_Click(object? sender, RoutedEventArgs e)
    {
        // The same switch as TalkBuddy's "Stay completely offline": a helper that is already open still waits.
        if (SharedSettings.Load().OfflineMode)
        {
            PictureEngineLog.IsVisible = true;
            PictureEngineLog.Text = "TalkBuddy is set to stay completely offline, so this download waits. Turn that off in TalkBuddy's settings when you want a picture engine.";
            return;
        }
        PictureEngineBtn.IsEnabled = false;
        PictureEngineProgress.IsVisible = true;
        PictureEngineLog.IsVisible = true;
        var installer = new Services.EngineInstaller();
        installer.Log += s => Avalonia.Threading.Dispatcher.UIThread.Post(() => PictureEngineLog.Text = s);
        installer.Progress += p => Avalonia.Threading.Dispatcher.UIThread.Post(() => PictureEngineProgress.Value = p);
        try
        {
            await installer.InstallPictureEngineAsync(System.Threading.CancellationToken.None);
            RefreshPictureEngine();
            PictureEngineLog.Text = "The picture engine is ready. TalkBuddy's Lightbox uses it the next time it opens.";
        }
        catch (Exception ex)
        {
            PictureEngineLog.Text = "The install didn't finish: " + ex.Message;
        }
        finally
        {
            PictureEngineProgress.IsVisible = false;
            PictureEngineBtn.IsEnabled = true;
        }
    }

    // ── NVIDIA's runtime for the classic engines ────────────────────────────

    private void RefreshClassicRuntime()
    {
        var wanted = Services.EngineInstaller.ClassicRuntimeVersionsWanted();
        // Without an NVIDIA card there is nothing to install: the classic engines use Vulkan or the processor.
        ClassicRuntimeCard.IsVisible = wanted.Length > 0;
        if (wanted.Length == 0) return;
        bool all = wanted.All(Services.EngineInstaller.HasClassicRuntime);
        ClassicRuntimeStatus.Text = all
            ? "Installed. TalkBuddy's classic chat and picture engines, kept for computers that stay offline, can use your NVIDIA card."
            : "Lets TalkBuddy's classic engines, kept for computers that stay offline, use your NVIDIA card instead of the processor (about 10 times faster). NVIDIA's runtime files, about 1 GB. The built-in engines don't need this.";
        ClassicRuntimeBtn.Content = all ? "Installed" : "Install";
        ClassicRuntimeBtn.IsEnabled = !all;
    }

    private async void ClassicRuntimeBtn_Click(object? sender, RoutedEventArgs e)
    {
        ClassicRuntimeBtn.IsEnabled = false;
        ClassicRuntimeProgress.IsVisible = true;
        ClassicRuntimeLog.IsVisible = true;
        var installer = new Services.EngineInstaller();
        installer.Log += s => Avalonia.Threading.Dispatcher.UIThread.Post(() => ClassicRuntimeLog.Text = s);
        installer.Progress += p => Avalonia.Threading.Dispatcher.UIThread.Post(() => ClassicRuntimeProgress.Value = p);
        try
        {
            await installer.InstallClassicRuntimeAsync(System.Threading.CancellationToken.None);
            RefreshClassicRuntime();
            ClassicRuntimeLog.Text = "Done. The classic engines use your graphics card the next time TalkBuddy starts.";
        }
        catch (Exception ex)
        {
            ClassicRuntimeLog.Text = "The install didn't finish: " + ex.Message;
            ClassicRuntimeBtn.IsEnabled = true;
        }
        finally
        {
            ClassicRuntimeProgress.IsVisible = false;
        }
    }

    // ── Voice ───────────────────────────────────────────────────────────────

    private void RefreshVoice()
    {
        bool basics = Services.VoiceInstaller.Has(Services.VoiceInstaller.Speaking) && Services.VoiceInstaller.Has(Services.VoiceInstaller.Listening);
        bool accurate = Services.VoiceInstaller.Has(Services.VoiceInstaller.AccurateListening);
        VoiceStatus.Text = basics
            ? "Installed. Talk with the microphone beside TalkBuddy's message box, and hear replies with \"listen\" or Settings > Voice."
            : "Talk with TalkBuddy and hear it answer, all on this computer: a speaking voice (Kokoro) and a listening model (Whisper), about 225 MB.";
        VoiceBtn.Content = basics ? "Installed" : "Install";
        VoiceBtn.IsEnabled = !basics;
        AccurateVoiceBtn.IsVisible = basics && !accurate;
    }

    private async Task InstallVoiceAsync(params Services.VoiceInstaller.VoiceFile[] files)
    {
        VoiceBtn.IsEnabled = false;
        AccurateVoiceBtn.IsEnabled = false;
        VoiceProgress.IsVisible = true;
        VoiceLog.IsVisible = true;
        var installer = new Services.VoiceInstaller();
        installer.Log += s => Avalonia.Threading.Dispatcher.UIThread.Post(() => VoiceLog.Text = s);
        installer.Progress += p => Avalonia.Threading.Dispatcher.UIThread.Post(() => VoiceProgress.Value = p);
        try
        {
            await installer.InstallAsync(files, System.Threading.CancellationToken.None);
            VoiceLog.Text = "Done. TalkBuddy can talk and listen now; nothing else needs the internet.";
        }
        catch (Exception ex)
        {
            VoiceLog.Text = "The download didn't finish: " + ex.Message;
        }
        finally
        {
            VoiceProgress.IsVisible = false;
            AccurateVoiceBtn.IsEnabled = true;
            RefreshVoice();
        }
    }

    private async void VoiceBtn_Click(object? sender, RoutedEventArgs e) =>
        await InstallVoiceAsync(Services.VoiceInstaller.Speaking, Services.VoiceInstaller.Listening);

    private async void AccurateVoiceBtn_Click(object? sender, RoutedEventArgs e) =>
        await InstallVoiceAsync(Services.VoiceInstaller.AccurateListening);

    // ── Updates ─────────────────────────────────────────────────────────────

    private Services.UpdateChecker.Release? _latestRelease;
    private string? _updatePage;
    private System.Threading.CancellationTokenSource? _updateCancellation;

    private async Task CheckForUpdateAsync()
    {
        _latestRelease = null;
        _updatePage = null;
        UpdateChoices.IsVisible = false;
        UpdateAppOption.IsVisible = false;
        UpdateChatOption.IsVisible = false;
        UpdatePictureOption.IsVisible = false;
        UpdateProgress.IsVisible = false;
        UpdateCancelBtn.IsVisible = false;
        UpdateBtn.IsEnabled = false;
        UpdateBtn.Content = "Check now";
        UpdateStatus.Text = "Checking for a newer TalkBuddy…";
        var current = Services.UpdateChecker.CurrentVersion();
        try
        {
            var latest = await Services.UpdateChecker.LatestAsync(System.Threading.CancellationToken.None);
            if (latest is null)
            {
                UpdateStatus.Text = $"You have TalkBuddy {current.ToString(3)}. No releases are published yet.";
                UpdateBtn.Content = "Check again";
                UpdateBtn.IsEnabled = true;
                return;
            }

            _latestRelease = latest;
            _updatePage = latest.PageUrl;
            var appNewer = latest.Version > current;
            var appInstallable = appNewer && latest.AppZip?.CanInstall == true;
            UpdateAppOption.IsVisible = appInstallable;
            UpdateAppOption.IsChecked = appInstallable;
            if (appInstallable)
                UpdateAppOption.Content = $"TalkBuddy and online helper ({latest.Version.ToString(3)}, {latest.AppZip!.Size / 1_000_000:N0} MB)";

            UpdateChatOption.IsVisible = latest.ChatEngineZip?.CanInstall == true;
            UpdateChatOption.Content = latest.ChatEngineZip is { } chat
                ? $"Chat engine ({chat.Size / 1_000_000:N0} MB)" : "Chat engine";
            UpdateChatOption.IsChecked = false;
            UpdatePictureOption.IsVisible = latest.PictureEngineZip?.CanInstall == true;
            UpdatePictureOption.Content = latest.PictureEngineZip is { } picture
                ? $"Picture engine ({picture.Size / 1_000_000:N0} MB)" : "Picture engine";
            UpdatePictureOption.IsChecked = false;

            bool hasChoices = appInstallable || UpdateChatOption.IsVisible || UpdatePictureOption.IsVisible;
            UpdateChoices.IsVisible = hasChoices;
            if (appInstallable)
                UpdateStatus.Text = $"TalkBuddy {latest.Version.ToString(3)} is ready. Choose any engines to update too; TalkBuddy will reopen when it finishes.";
            else if (appNewer)
                UpdateStatus.Text = latest.AppZip is null
                    ? $"TalkBuddy {latest.Version.ToString(3)} is out, but this release has no standard app zip. Use the release page to update by hand."
                    : $"TalkBuddy {latest.Version.ToString(3)} is out, but GitHub did not provide a verified app download. Use the release page to update by hand.";
            else
                UpdateStatus.Text = $"You have the newest TalkBuddy ({current.ToString(3)}). You can still choose an engine to update.";

            UpdateBtn.Content = hasChoices ? "Update selected" : appNewer ? "Open the release page" : "Check again";
            UpdateBtn.IsEnabled = appInstallable || !hasChoices;
        }
        catch (Exception)
        {
            UpdateStatus.Text = $"You have TalkBuddy {current.ToString(3)}. Couldn't reach GitHub to check for a newer one; try again later.";
            UpdateBtn.Content = "Check again";
            UpdateBtn.IsEnabled = true;
        }
    }

    private void UpdateChoice_Changed(object? sender, RoutedEventArgs e)
    {
        if (_latestRelease is null) return;
        var any = UpdateAppOption.IsChecked == true || UpdateChatOption.IsChecked == true || UpdatePictureOption.IsChecked == true;
        var appNewer = _latestRelease.Version > Services.UpdateChecker.CurrentVersion();
        UpdateBtn.IsEnabled = any || appNewer;
        UpdateBtn.Content = any ? "Update selected"
            : appNewer && _latestRelease.AppZip?.CanInstall != true ? "Open the release page" : "Check again";
    }

    private void CancelUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (_updateCancellation is null) return;
        UpdateCancelBtn.IsEnabled = false;
        UpdateStatus.Text = "Canceling the download…";
        _updateCancellation.Cancel();
    }

    private async void UpdateBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_latestRelease is null)
        {
            await CheckForUpdateAsync();
            return;
        }

        bool app = UpdateAppOption.IsChecked == true;
        bool chat = UpdateChatOption.IsChecked == true;
        bool picture = UpdatePictureOption.IsChecked == true;
        if (!app && !chat && !picture)
        {
            if (_latestRelease.Version > Services.UpdateChecker.CurrentVersion()
                && _latestRelease.AppZip?.CanInstall != true
                && _updatePage is { } page && Services.UpdateChecker.IsOurPage(page))
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true }); }
                catch { UpdateStatus.Text = "Couldn't open the browser. The page is " + page; }
            }
            else await CheckForUpdateAsync();
            return;
        }

        var current = Services.UpdateChecker.CurrentVersion();
        if (!app && (chat || picture) && current < new Version(1, 2, 1))
        {
            UpdateStatus.Text = "Select the TalkBuddy update too. This version needs it before it can install engine updates automatically.";
            return;
        }
        if (Services.UpdateInstaller.TalkBuddyIsRunning(AppContext.BaseDirectory))
        {
            UpdateStatus.Text = "Save your work and close TalkBuddy, then press Update selected again. Your shortcut and folder will stay the same.";
            return;
        }

        UpdateBtn.IsEnabled = false;
        UpdateAppOption.IsEnabled = false;
        UpdateChatOption.IsEnabled = false;
        UpdatePictureOption.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        UpdateProgress.Value = 0;
        UpdateCancelBtn.IsVisible = true;
        UpdateCancelBtn.IsEnabled = true;
        using var cancellation = new System.Threading.CancellationTokenSource();
        _updateCancellation = cancellation;
        Services.UpdateInstaller.PreparedUpdate? prepared = null;
        try
        {
            var installer = new Services.UpdateInstaller();
            installer.ProgressChanged += progress => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                UpdateStatus.Text = progress.Message;
                UpdateProgress.Value = progress.Fraction * 100;
            });
            prepared = await installer.DownloadAndPrepareAsync(_latestRelease, app, chat, picture,
                cancellation.Token);

            var runner = app ? Path.Combine(prepared.AppDirectory!, "TalkBuddy.exe") : Path.Combine(AppContext.BaseDirectory, "TalkBuddy.exe");
            var start = new System.Diagnostics.ProcessStartInfo(runner)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(runner)!,
            };
            start.ArgumentList.Add("--apply-update");
            start.ArgumentList.Add(Path.GetFullPath(AppContext.BaseDirectory));
            start.ArgumentList.Add(prepared.WorkDirectory);
            start.ArgumentList.Add(prepared.AppDirectory ?? "");
            start.ArgumentList.Add(prepared.ChatDirectory ?? "");
            start.ArgumentList.Add(prepared.PictureDirectory ?? "");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            _ = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Windows couldn't start the update process.");
            prepared = null; // The child updater now owns and removes the staging folder.
            UpdateStatus.Text = "The update is ready. TalkBuddy will close, update in place, and reopen.";
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else Close();
        }
        catch (Exception ex)
        {
            if (prepared is not null) Services.UpdateInstaller.TryDelete(prepared.WorkDirectory);
            UpdateProgress.IsVisible = false;
            UpdateStatus.Text = ex is OperationCanceledException
                ? "The update was canceled. Nothing was changed."
                : "The update didn't start: " + ex.Message;
            UpdateBtn.IsEnabled = true;
            UpdateAppOption.IsEnabled = true;
            UpdateChatOption.IsEnabled = true;
            UpdatePictureOption.IsEnabled = true;
        }
        finally
        {
            _updateCancellation = null;
            UpdateCancelBtn.IsVisible = false;
            UpdateCancelBtn.IsEnabled = true;
        }
    }

    private void LlamaCppSetupBtn_Click(object? sender, RoutedEventArgs e) =>
        ShowTool("llamacpp", () => new LlamaCppSetupWindow());
}

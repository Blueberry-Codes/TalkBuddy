using System;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using TalkBuddy.Backends;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The loading card: while a model loads (picked, auto-loaded at start, or reloaded to answer a
// message), a glass card says what's loading, how far along it is (the built-in engine reports real
// progress; the classic engine gets a moving bar), how long it's been, and, for a model bigger than
// the graphics card's memory, that part of it will run on the processor and be slower.
public partial class MainWindow
{
    private int _loadingDepth;
    private DispatcherTimer? _loadingTimer;
    private DateTime _loadingStarted;
    private double _loadingProgress = -1;
    private Action<double>? _loadingProgressHandler;
    private ILocalModelBackend? _loadingBackend;

    /// <summary>True when the model file is bigger than the NVIDIA graphics memory (so part runs on the processor).</summary>
    private static bool IsBiggerThanGraphicsMemory(string modelPath)
    {
        try
        {
            long size = ModelFolders.ModelSize(modelPath);
            long vram = GpuInfo.CudaGpus.Sum(g => g.VramBytes);
            return vram > 0 && size * 1.08 > vram;
        }
        catch { return false; }
    }

    private static string SizeText(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):F1} GB" : $"{bytes / (double)(1L << 20):F0} MB";

    /// <summary>Shows the loading card until the returned handle is disposed (nested loads share one card).</summary>
    private IDisposable BeginLoadingCard(string modelPath)
    {
        if (_loadingDepth++ == 0)
        {
            long size = 0;
            size = ModelFolders.ModelSize(modelPath);
            var name = ModelFolders.DisplayName(modelPath);
            LoadingTitle.Text = $"Loading {name}";
            LoadingDetail.Text = size > 0 ? $"{SizeText(size)}, reading the model file…" : "Reading the model file…";
            LoadingOrb.Core = _soulColors.Core; LoadingOrb.Edge = _soulColors.Edge; LoadingOrb.Deep = _soulColors.Deep;
            LoadingOrb.Animate = Motion.Enabled;

            bool shared = IsBiggerThanGraphicsMemory(modelPath);
            long vram = GpuInfo.CudaGpus.Sum(g => g.VramBytes);
            LoadingNote.Text = shared
                ? $"This model is bigger than your graphics card's memory ({SizeText(vram)}), so part of it runs on the processor. "
                  + (GgufReader.Read(modelPath) is { IsMixtureOfExperts: true }
                      ? "As a mixture-of-experts model it should still reply quickly."
                      : "It works, but replies will be slower.")
                : size > 8L << 30 ? "Big models can take a minute or two the first time; after that Windows keeps them ready." : "";
            LoadingNotePanel.IsVisible = LoadingNote.Text.Length > 0;

            _loadingProgress = -1;
            LoadingBar.IsIndeterminate = Motion.Enabled;
            LoadingBar.Value = 0;
            _loadingBackend = _backend as ILocalModelBackend;
            _loadingProgressHandler = p => Dispatcher.UIThread.Post(() => _loadingProgress = p);
            if (_loadingBackend is not null) _loadingBackend.OnLoadProgress += _loadingProgressHandler;

            _loadingStarted = DateTime.UtcNow;
            _loadingTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => TickLoadingCard());
            _loadingTimer.Start();

            Ambient.Mood = OrbMood.Thinking;
            LoadingCard.IsVisible = true;
            EmptyState.Opacity = 0.25;
            _ = Motion.Bloom(LoadingCard, 0.96, 6, 260);
        }
        else if (!ReferenceEquals(_loadingBackend, _backend) && _loadingProgressHandler is not null)
        {
            // A nested load on a different backend (the classic engine handing over to the built-in
            // one): follow the new backend's progress.
            if (_loadingBackend is not null) _loadingBackend.OnLoadProgress -= _loadingProgressHandler;
            _loadingBackend = _backend as ILocalModelBackend;
            if (_loadingBackend is not null) _loadingBackend.OnLoadProgress += _loadingProgressHandler;
            _loadingProgress = -1;
        }
        return new LoadingHandle(this);
    }

    private void TickLoadingCard()
    {
        var secs = (int)(DateTime.UtcNow - _loadingStarted).TotalSeconds;
        var elapsed = secs >= 60 ? $"{secs / 60}:{secs % 60:00}" : $"{secs}s";
        if (_loadingProgress >= 0)
        {
            LoadingBar.IsIndeterminate = false;
            LoadingBar.Value = _loadingProgress;
            var stage = _loadingProgress >= 0.96 ? "getting ready to talk" : "reading the model file";
            LoadingDetail.Text = $"{_loadingProgress:P0}, {stage}… {elapsed}";
        }
        else
        {
            var text = LoadingDetail.Text ?? "";
            var cut = text.LastIndexOf('…');
            LoadingDetail.Text = (cut >= 0 ? text[..(cut + 1)] : text) + " " + elapsed;
        }
    }

    private void EndLoadingCard()
    {
        if (_loadingDepth == 0 || --_loadingDepth > 0) return;
        _loadingTimer?.Stop();
        _loadingTimer = null;
        if (_loadingBackend is not null && _loadingProgressHandler is not null)
            _loadingBackend.OnLoadProgress -= _loadingProgressHandler;
        _loadingBackend = null;
        _loadingProgressHandler = null;
        LoadingCard.IsVisible = false;
        EmptyState.Opacity = 1;
        Ambient.Mood = HeaderOrb.Mood;
    }

    private sealed class LoadingHandle(MainWindow owner) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (Dispatcher.UIThread.CheckAccess()) owner.EndLoadingCard();
            else Dispatcher.UIThread.Post(owner.EndLoadingCard);
        }
    }
}

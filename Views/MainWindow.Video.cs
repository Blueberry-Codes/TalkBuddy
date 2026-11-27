using System.Threading.Tasks;
using Avalonia.Interactivity;
using TalkBuddy.Backends;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Video Studio, from the main window: opening it (the More menu, "/video", the Lightbox),
// handing it the graphics card, and keeping chat and pictures out of its way while it films.
public partial class MainWindow
{
    private VideoStudioWindow? _videoStudio;
    private bool _videoBusy;          // a clip is being made: chat and the Lightbox wait
    private bool _videoPausedChat;    // the studio paused the chat model; it comes back when the studio closes

    private void VideoStudioBtn_Click(object? sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        CommandPopup.IsOpen = false;
        OpenVideoStudio();
    }

    /// <summary>Opens the Video Studio (or brings it forward), optionally starting from a picture.</summary>
    internal void OpenVideoStudio(string? picture = null)
    {
        if (ToolWindows.Bring(_videoStudio))
        {
            if (picture is not null) _videoStudio!.UsePicture(picture);
            return;
        }
        var win = new VideoStudioWindow(_settings, _saveSettings, PrepareGpuForVideoStudioAsync,
            busy => { _videoBusy = busy; UpdateChatAvailability(); }, VideoGpuBusyReason)
        {
            OpenLightboxRequested = OpenImageStudio,
            GetModelsRequested = CompanionAvailable ? () => LaunchCompanion() : null,
            GetHelperFilesRequested = CompanionAvailable ? GetHelperFiles : null,
            DescribeRequested = DescribeVideoAsync,
        };
        if (picture is not null) win.UsePicture(picture);
        _videoStudio = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_videoStudio, win)) _videoStudio = null;
            // A clip still letting go of the card reports itself done in a moment; chat waits for that
            if (_videoPausedChat && !_videoBusy && !_quitPending)   // never reload chat while TalkBuddy quits
            {
                _videoPausedChat = false;
                if (ModelIsFree && _backend is ILocalModelBackend { IsModelLoaded: false }) _ = ResumeChatModelAsync();
            }
        };
        ToolWindows.Show(win, this);
    }

    /// <summary>
    /// Video needs the whole graphics card: stop the Lightbox's and chat's picture engines, and pause
    /// the chat model unless Settings say never (it wakes on the next message, or when the studio closes).
    /// </summary>
    private async Task PrepareGpuForVideoStudioAsync()
    {
        _imageStudio?.ReleaseEngineForVideo();
        if (!_chatPainting) _chatPictures?.ReleaseEngine();
        if (_backend is ILocalModelBackend { IsModelLoaded: true } local && _settings.PauseChatWhilePainting != "Never")
        {
            SetStatus("The chat model is resting while a video is made. It comes back afterwards.");
            await Task.Run(local.UnloadModel);
            _videoPausedChat = true;
        }
    }

    /// <summary>Descriptions written this session, so another take of the same words doesn't wake the chat model again.</summary>
    private readonly Dictionary<string, string> _videoDescriptions = new();

    /// <summary>
    /// Prompt enhancement for the Video Studio (the same setting as /picture). The studio calls this while it holds the
    /// graphics card, so no chat turn can start meanwhile. If the studio rested the chat model for an earlier take, it
    /// wakes for the rewrite and the take rests it again before filming. Never throws except when cancelled.
    /// </summary>
    internal async Task<VideoDescription> DescribeVideoAsync(VideoDescribeRequest request, Action<string> stage, CancellationToken ct)
    {
        var setting = _settings.PictureEnhancement;
        if (!VideoPromptWriter.IsOn(setting)) return new(null, null);
        bool bySoul = setting == "Soul";
        var soulName = _souls.Active?.Name is { Length: > 0 } n ? n : "Your soul";
        var by = bySoul ? $"{soulName}'s description" : "Detailed description";
        var system = VideoPromptWriter.Instruction(bySoul, _souls.Active?.SystemPrompt);
        var ask = VideoPromptWriter.Request(request);
        var key = system + "\n\n" + ask;
        if (_videoDescriptions.TryGetValue(key, out var known)) return new(known, by);

        if (_backend is not { } backend || !_modelLoaded)
            return new(null, null, "no chat model is loaded to write a detailed description");
        if (backend is ILocalModelBackend { IsModelLoaded: false } local)
        {
            if (string.IsNullOrEmpty(_settings.LastModelPath))
                return new(null, null, "no chat model is loaded to write a detailed description");
            stage("Waking the chat model to write the description…");
            try
            {
                using (BeginLoadingCard(_settings.LastModelPath))
                    await local.LoadModelAsync(_settings.LastModelPath, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            ct.ThrowIfCancellationRequested();
            if (!local.IsModelLoaded) return new(null, null, "the chat model couldn't wake up to write a description");
        }

        stage(bySoul ? $"{soulName} is describing the clip…" : "Writing a detailed description…");
        var text = await WriteDescriptionAsync(backend, system, ask, ct);
        if (text is null) return new(null, null, "the chat model couldn't write a description just now");
        if (_videoDescriptions.Count >= 32) _videoDescriptions.Clear();
        _videoDescriptions[key] = text;
        return new(text, by);
    }

    /// <summary>Why the Video Studio can't film right now, or null when the card is free for it.</summary>
    private string? VideoGpuBusyReason()
    {
        if (_chatPainting) return "A picture is being painted in the chat. Film when it's done.";
        if (!_isIdle) return "Chat is replying. Film when the reply is done, or stop it.";
        if (_loadingChatModel) return "A chat model is loading. Film when it's ready.";
        if (_soulSampleActive) return "A soul is saying hello. Film in a moment.";
        if (StudioIsWorking) return "The Lightbox is busy (painting, or Bring to life is filming). Film when it's done.";
        return null;
    }

    /// <summary>Why the Lightbox can't paint right now because of a video, or null.</summary>
    private string? LightboxVideoBusyReason() =>
        _videoBusy ? "The Video Studio is making a clip with the graphics card. You can paint again when it's done." : null;
}

using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Views;

// Pictures in the chat: "/picture a fox asleep in the snow" paints right in the conversation with the
// picture model the Lightbox last used (and its helper files), shows a live preview while it paints,
// and keeps the finished picture in the chat (saved next to the Lightbox's pictures, so it also shows
// up in the Lightbox album). It behaves like a reply: Stop works, chat waits, Retry repaints.
public partial class MainWindow
{
    /// <summary>Chat's own picture service, so painting here never changes the Lightbox's choices.</summary>
    private ImageGenService? _chatPictures;

    private static readonly Regex PictureCommand = new(@"^/(?:picture|pic|paint|draw)\b\s*(?<what>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>True for "/picture ..." (also /pic, /paint, /draw); <paramref name="description"/> is the rest.</summary>
    internal static bool IsPictureCommand(string text, out string description)
    {
        var m = PictureCommand.Match(text.Trim());
        description = m.Success ? m.Groups["what"].Value.Trim() : "";
        return m.Success;
    }

    private string? ChatPictureModelPath()
    {
        if (string.IsNullOrEmpty(_settings.LastImageModelName)) return null;
        var path = string.IsNullOrEmpty(_settings.ImageModelsFolder)
            ? _settings.LastImageModelName
            : Path.Combine(_settings.ImageModelsFolder, _settings.LastImageModelName);
        return File.Exists(path) ? path : null;
    }

    private string ChatPicturesFolder => string.IsNullOrEmpty(_settings.GenerationsFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Generations")
        : _settings.GenerationsFolder;

    private async void PaintInChat(string typed, string description, bool replaceLastExchange, bool fromComposer)
    {
        if (!ModelIsFree || Documents.IsBusy) { SetStatus("Wait for the current reply or picture to finish, then try again."); return; }
        if (description.Length == 0)
        {
            SetStatus("Describe the picture after /picture, for example: /picture a fox asleep in fresh snow at dawn");
            return;
        }
        var modelPath = ChatPictureModelPath();
        if (modelPath is null)
        {
            SetStatus("Pick a picture model in the Lightbox first (the picture button at the top), then /picture paints here.");
            return;
        }

        if (replaceLastExchange)
        {
            _chat.RemoveLastExchange();
            while (_bobbles.Count > 0)
            {
                var last = _bobbles[^1]; _bobbles.RemoveAt(_bobbles.Count - 1);
                if (last.IsUser) break;
            }
        }
        if (fromComposer) InputBox.Clear();
        _isIdle = false; _userScrolled = false; _wasStopped = false;
        _chat.AddUserMessage(typed);
        _bobbles.Add(new ChatBubbleVM { Role = MessageRole.User, Content = typed, Arrives = true });
        var bubble = new ChatBubbleVM { Role = MessageRole.Assistant, IsStreaming = true, Arrives = true, ProgressText = "Getting the brushes ready…" };
        _bobbles.Add(bubble);
        SetSendingState(true);
        SetStatus("Painting…");
        SaveChatTurn();
        ScrollToBottom();

        var cancellation = new CancellationTokenSource();
        _cts = cancellation;
        var ct = cancellation.Token;

        var service = _chatPictures ??= new ImageGenService { EngineIdleReleaseSeconds = 120 };
        void OnProgress(int step, int total) => Dispatcher.UIThread.Post(() =>
        {
            if (total > 0) bubble.ProgressText = $"Painting… step {step} of {total}";
        });
        void OnStage(string line) => Dispatcher.UIThread.Post(() =>
        {
            if (!line.StartsWith("Painting", StringComparison.Ordinal)) bubble.ProgressText = line;
        });
        void OnPreview(byte[] png) => Dispatcher.UIThread.Post(() =>
        {
            if (!bubble.IsStreaming) return;
            try { var old = bubble.Picture; bubble.Picture = new Bitmap(new MemoryStream(png)); old?.Dispose(); } catch { }
        });
        service.ProgressUpdated += OnProgress;
        service.StageChanged += OnStage;
        service.PreviewReady += OnPreview;

        string? failure = null;
        string? savedPath = null;
        Bitmap? finished = null;
        try
        {
            // The Lightbox's own engine steps aside (it isn't busy: ModelIsFree says so).
            _imgGen?.ReleaseEngine();
            service.ConfigureFromSettings(_settings);

            var arch = service.InspectModel(modelPath);
            var recipe = ImageRecipes.For(arch, Path.GetFileName(modelPath));
            int side = recipe?.LongSide ?? Math.Max(_settings.ImageWidth, _settings.ImageHeight);
            var p = new ImageGenParams(description,
                Width: recipe is not null ? side : _settings.ImageWidth,
                Height: recipe is not null ? side : _settings.ImageHeight,
                Steps: recipe?.Steps ?? _settings.ImageSteps,
                CfgScale: recipe?.Cfg ?? _settings.ImageCfgScale,
                SamplerName: recipe?.Sampler ?? _settings.ImageSampler,
                Seed: -1,
                UseKarras: recipe?.Karras ?? _settings.ImageKarras);

            if (service.NeedsLoad(modelPath))
            {
                bubble.ProgressText = $"Loading {Path.GetFileNameWithoutExtension(modelPath)}…";
                await service.LoadModelAsync(modelPath, ct);
            }
            finished = await service.GenerateAsync(p, ct);
            savedPath = await Task.Run(() =>
            {
                Directory.CreateDirectory(ChatPicturesFolder);
                var slug = Regex.Replace(description.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
                if (slug.Length > 40) slug = slug[..40].TrimEnd('_');
                var path = Path.Combine(ChatPicturesFolder, $"talkbuddy_{DateTime.Now:yyyyMMdd_HHmmss}_{slug}.png");
                finished.Save(path);
                return path;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            service.ProgressUpdated -= OnProgress;
            service.StageChanged -= OnStage;
            service.PreviewReady -= OnPreview;
        }

        if (ReferenceEquals(_cts, cancellation)) _cts = null;
        cancellation.Dispose();
        var stopped = _wasStopped || ct.IsCancellationRequested;
        _wasStopped = false;
        bubble.IsStreaming = false;
        if (savedPath is not null && finished is not null)
        {
            var old = bubble.Picture;
            bubble.Picture = finished;
            if (!ReferenceEquals(old, finished)) old?.Dispose();
            bubble.ImagePath = savedPath;
            bubble.Content = $"*{description}*";
            _chat.AddPictureMessage(bubble.Content, savedPath);
        }
        else
        {
            var message = stopped
                ? "Stopped before the picture was finished. You can retry."
                : $"Couldn't paint this: {failure ?? "the engine finished without a picture"}. Use Retry below your message to try again.";
            var preview = bubble.Picture; bubble.Picture = null; preview?.Dispose();
            bubble.FailureMessage = message;
            bubble.IsStopped = stopped;
            _chat.AddAssistantMessage("", stopped, message);
        }
        _isIdle = true;
        SetSendingState(false);
        SaveChatTurn();
        SelectCurrentInSidebar(); ScrollToBottom();
        if (savedPath is not null) SetStatus($"Painted with {Path.GetFileNameWithoutExtension(modelPath)}. Click the picture to open it; it's also in the Lightbox album.");
    }

    /// <summary>Restores a saved chat picture into its bubble (scaled for the chat, so long chats stay light).</summary>
    private static Bitmap? LoadChatPicture(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try { using var s = File.OpenRead(path); return Bitmap.DecodeToWidth(s, 880); }
        catch { return null; }
    }
}

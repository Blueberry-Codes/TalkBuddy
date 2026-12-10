using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using SkiaSharp;
using TalkBuddy.Backends;
using TalkBuddy.Controls;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// Showing pictures to the chat model. Pictures come from the attach button, a drop on the chat, or a paste (a screenshot
/// with Win+Shift+S, then Ctrl+V), wait beside the box as small thumbnails, and go with the next message. They're
/// accepted only when the model can see them (<see cref="ILLMBackend.CanSeePicturesAsync"/>); otherwise a toast says why.
/// </summary>
public partial class MainWindow
{
    private readonly List<string> _pendingPictures = [];   // TalkBuddy's copies, waiting for the next message

    private void InitializePictures()
    {
        AttachmentArea.PicturesChosen = paths => _ = AddPicturesAsync(paths.Select(p => (Path.GetFileName(p), (Func<string>)(() => ChatPictures.Import(p)))).ToList());
        InputBox.PastingFromClipboard += InputBox_PastingFromClipboard;
    }

    /// <summary>The pictures that go with the next message (the composer's strip), or null.</summary>
    private IReadOnlyList<string>? TakePendingPictures()
    {
        if (_pendingPictures.Count == 0) return null;
        var taken = _pendingPictures.ToList();
        _pendingPictures.Clear();
        RefreshPendingPictures();
        return taken;
    }

    private bool HasPendingPictures => _pendingPictures.Count > 0;

    /// <summary>Null when the chat model can see pictures, otherwise why not, in plain words.</summary>
    private async Task<string?> WhyNoPicturesAsync()
    {
        if (_backend is not { } backend || !_modelLoaded) return "Choose a chat model first, then you can show it pictures.";
        if (await backend.CanSeePicturesAsync(CancellationToken.None)) return null;
        var name = _models.Active?.DisplayName is { Length: > 0 } n ? n : "This model";
        if (ReaderToGet() is { } reader)
            return $"{name} can't see pictures yet. It needs its picture reader, the one made for {reader.MadeFor} ({reader.SizeText}).";
        return backend switch
        {
            EngineBackend => $"{name} can't see pictures. A model sees with its picture reader: a file with \"mmproj\" in its name, kept in the same folder. Models that can see usually offer one beside the model download.",
            OllamaBackend => $"{name} can't see pictures in Ollama. Models whose abilities include \"vision\" can.",
            LlamaCppBackend => "The llama.cpp server wasn't started with a picture reader (--mmproj), so its model can't see pictures.",
            _ => "The classic engine can't show pictures to a model. The built-in engine can (Settings, Chat).",
        };
    }

    /// <summary>The picture reader the online helper could fetch for the chat model, when it has none and one is known.</summary>
    private PictureReaders.Reader? ReaderToGet() =>
        CompanionAvailable && _backend?.ModelFileForPictures is { } model ? PictureReaders.Missing(model) : null;

    /// <summary>
    /// Opens the online helper with the model's picture reader filled in: saved beside the model and named after it
    /// (the helper works the name out from the model's path), so the next picture finds it.
    /// </summary>
    private void GetPictureReader(string modelPath, PictureReaders.Reader reader)
    {
        if (!CompanionAvailable) return;
        var name = _models.Active?.DisplayName is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(modelPath);
        if (LaunchCompanion("--get", reader.Id, "--for", name, "--beside", modelPath))
            ShowToast("The online helper is open. Press Download there, then show your picture again.", "IconGlobe");
    }

    /// <summary>Copies pictures in (made smaller) and lines them up for the next message.</summary>
    private async Task AddPicturesAsync(IReadOnlyList<(string Name, Func<string> Import)> pictures)
    {
        if (pictures.Count == 0) return;
        if (await WhyNoPicturesAsync() is { } why)
        {
            // A reader the online helper can fetch: offered right there, ready to download beside the model
            if (ReaderToGet() is { } reader && _backend?.ModelFileForPictures is { } model)
                ShowToast(why, "IconPicture", "Get it", () => GetPictureReader(model, reader));
            else
                ShowToast(why, "IconPicture");
            return;
        }
        int room = ChatPictures.MaxPerMessage - _pendingPictures.Count;
        if (room <= 0)
        {
            ShowToast($"One message can carry {ChatPictures.MaxPerMessage} pictures. Send these first, or remove one.", "IconPicture");
            return;
        }
        var results = await Task.Run(() => pictures.Take(room).Select(p =>
        {
            try { return (p.Name, Path: p.Import(), Error: (string?)null); }
            catch (Exception ex) { return (p.Name, Path: (string?)null, Error: ex.Message); }
        }).ToList());
        foreach (var r in results) if (r.Path is { } path) _pendingPictures.Add(path);
        RefreshPendingPictures();
        RefreshSendButton();
        if (results.FirstOrDefault(r => r.Error is not null) is { Error: { } error } failed)
            ShowToast($"Couldn't use {failed.Name}: {error}", "IconInfo");
        else if (pictures.Count > room)
            ShowToast($"Only {room} more fit in one message; the rest were left out.", "IconPicture");
        InputBox.Focus();
    }

    private void RemovePendingPicture(string path)
    {
        _pendingPictures.Remove(path);
        ChatPictures.Delete([path]);
        RefreshPendingPictures();
        RefreshSendButton();
    }

    private void RefreshPendingPictures()
    {
        PendingPicturesPanel.Children.Clear();
        var ghost = this.TryFindResource("HearthGhost", ActualThemeVariant, out var t) ? t as ControlTheme : null;
        foreach (var path in _pendingPictures)
        {
            Bitmap? thumb = null;
            try { using var s = File.OpenRead(path); thumb = Bitmap.DecodeToWidth(s, 160); }
            catch { }
            var frame = new Border
            {
                Width = 64, Height = 64, CornerRadius = new CornerRadius(12), ClipToBounds = true, BorderThickness = new Thickness(1),
                Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill },
            };
            frame[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("GlassEdge");
            var remove = new Button
            {
                Theme = ghost, Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(0),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
                Margin = new Thickness(0, -8, -8, 0),
                Content = new HearthIcon { Data = this.TryFindResource("IconX", ActualThemeVariant, out var x) ? x as Geometry : null, Size = 12 },
            };
            remove[!Button.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("GlassBg");
            ToolTip.SetTip(remove, "Remove this picture");
            remove.Click += (_, _) => RemovePendingPicture(path);
            PendingPicturesPanel.Children.Add(new Panel { Margin = new Thickness(0, 6, 14, 0), Children = { frame, remove } });
        }
        PendingPicturesPanel.IsVisible = _pendingPictures.Count > 0;
    }

    /// <summary>A pasted picture (a screenshot, or "Copy image" in a browser) joins the next message; pasted words still paste.</summary>
    private async void InputBox_PastingFromClipboard(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            using var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is null) return;
            using var png = new MemoryStream();
            bitmap.Save(png, new PngBitmapEncoderOptions());
            var bytes = png.ToArray();
            await AddPicturesAsync([("the pasted picture", () => { using var data = SKData.CreateCopy(bytes); return ChatPictures.Import(data); })]);
        }
        catch { }
    }
}

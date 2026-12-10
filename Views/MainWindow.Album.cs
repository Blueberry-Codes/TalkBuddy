using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Album window (every picture and clip), and what it asks the rest of TalkBuddy to do: open a picture in the
// Lightbox, a clip in the Video Studio, put a picture in the chat message to ask about, or make a picture bigger.
public partial class MainWindow
{
    private AlbumWindow? _album;

    internal string AlbumFolder => string.IsNullOrEmpty(_settings.GenerationsFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "Generations")
        : _settings.GenerationsFolder;

    internal AlbumWindow OpenAlbum()
    {
        if (ToolWindows.Bring(_album)) return _album!;
        var win = new AlbumWindow(_settings, _saveSettings, AlbumFolder)
        {
            OpenPictureRequested = OpenAlbumPicture,
            OpenClipRequested = path => OpenVideoStudio(path),
            AskAboutRequested = AskAboutPicture,
            MakeBiggerRequested = MakeAlbumPictureBigger,
            EnhanceRequested = EnhanceAlbumPicture,
            AlbumChanged = () =>
            {
                _imageStudio?.AlbumChangedElsewhere();
                _videoStudio?.AlbumChangedElsewhere();
            },
        };
        _album = win;
        win.Closed += (_, _) => { if (ReferenceEquals(_album, win)) _album = null; };
        ToolWindows.Show(win, this);
        return win;
    }

    private void AlbumBtn_Click(object? sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        CommandPopup.IsOpen = false;
        OpenAlbum();
    }

    /// <summary>A picture from the album, shown in the Lightbox with its description back in the box.</summary>
    private void OpenAlbumPicture(string path)
    {
        OpenImageStudio();
        if (_imageStudio is { IsClosed: false } studio) studio.ShowAlbumPicture(path);
    }

    /// <summary>The Album's "Make it bigger": the Lightbox opens with the picture and makes a bigger copy in the album.</summary>
    private void MakeAlbumPictureBigger(string path, int factor)
    {
        OpenImageStudio();
        if (_imageStudio is { IsClosed: false } studio) studio.MakeBiggerFromAlbum(path, factor);
    }

    /// <summary>The Album's "Enhance in the Lightbox": the picture in the Lightbox's Enhance tab, ready to choose a size.</summary>
    private void EnhanceAlbumPicture(string path)
    {
        OpenImageStudio();
        if (_imageStudio is { IsClosed: false } studio) studio.EnhanceFromAlbum(path);
    }

    /// <summary>"Ask about it": the picture goes into the message being written, and the chat comes forward.</summary>
    internal async void AskAboutPicture(string path)
    {
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            int before = _pendingPictures.Count;
            await AddPicturesAsync([(Path.GetFileName(path), () => ChatPictures.Import(path))]);
            if (_pendingPictures.Count > before) SetStatus("The picture is in your message. Ask anything about it, then send.");
        }
        catch (Exception ex) { SetStatus("Couldn't add the picture: " + ex.Message); }
    }
}

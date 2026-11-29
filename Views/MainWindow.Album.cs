using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Helpers;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

// The Album window (every picture and clip), and what it asks the rest of TalkBuddy to do: open a picture in the
// Lightbox, a clip in the Video Studio, or put a picture in the chat message to ask about.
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

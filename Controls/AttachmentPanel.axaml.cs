using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Controls;

public partial class AttachmentPanel : UserControl
{
    public AttachmentManager Manager { get; } = new();
    private bool _editable = true;

    /// <summary>Pictures picked or dropped here go to the main window, which shows them to the model with the next message.</summary>
    public Action<IReadOnlyList<string>>? PicturesChosen { get; set; }

    public AttachmentPanel()
    {
        InitializeComponent();
        DocumentsList.ItemsSource = Manager.Items;
        Manager.Changed += UpdateState;
        Manager.BusyChanged += UpdateState;
        Manager.Status += status =>
        {
            StatusLabel.Text = status;
            StatusScroll.IsVisible = !string.IsNullOrEmpty(status);
        };
        UpdateState();
    }

    public void SetEditable(bool editable) { _editable = editable; UpdateState(); }

    private void UpdateState()
    {
        AttachBtn.IsEnabled = _editable && !Manager.IsBusy;
        DocumentsList.IsEnabled = _editable && !Manager.IsBusy;
        CancelReadBtn.IsVisible = Manager.IsBusy;
        DocumentsScroll.IsVisible = Manager.Items.Count > 0;
        SummaryLabel.Text = Manager.Items.Count == 0 ? "Drop documents or pictures here"
            : $"{Manager.Items.Count} document{(Manager.Items.Count == 1 ? "" : "s")} · {Manager.Items.Sum(item => item.Text.Length):N0} / {AttachmentManager.MaxTotalChars:N0} characters · saved with this chat";
    }

    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        if (!_editable) return;
        var all = paths.ToList();
        var pictures = all.Where(ChatPictures.IsPicture).ToList();
        if (pictures.Count > 0) PicturesChosen?.Invoke(pictures);
        var documents = all.Except(pictures).ToList();
        if (documents.Count > 0 || pictures.Count == 0) await Manager.AddFilesAsync(documents);
    }

    private async void AttachBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_editable || Manager.IsBusy || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Attach documents or pictures", AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("Documents and pictures") { Patterns = DocumentReader.SupportedExtensions.Concat(ChatPictures.Extensions).Select(ext => "*" + ext).ToArray() },
                    new FilePickerFileType("Documents") { Patterns = DocumentReader.SupportedExtensions.Select(ext => "*" + ext).ToArray() },
                    new FilePickerFileType("Pictures") { Patterns = ChatPictures.Extensions.Select(ext => "*" + ext).ToArray() },
                ],
            });
            await AddFilesAsync(files.Select(file => file.TryGetLocalPath()).OfType<string>());
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Couldn't open the document picker: " + ex.Message;
            StatusScroll.IsVisible = true;
        }
    }

    private void RemoveBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_editable && sender is Button { DataContext: DocumentAttachment document }) Manager.Remove(document);
    }

    private void CancelReadBtn_Click(object? sender, RoutedEventArgs e) => Manager.Cancel();

    public void HandleDragOver(DragEventArgs e)
    {
        e.DragEffects = _editable && !Manager.IsBusy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    public async void HandleDrop(DragEventArgs e)
    {
        e.Handled = true;
        if (!_editable || Manager.IsBusy) return;
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
        await AddFilesAsync(paths);
    }
}

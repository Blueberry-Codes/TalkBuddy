using Avalonia.Input;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class MainWindow
{
    private bool _restoringAttachments;
    private AttachmentManager Documents => AttachmentArea.Manager;

    private void InitializeDocuments()
    {
        Documents.Changed += () =>
        {
            if (!_restoringAttachments) AutoSaveConversation();
        };
        Documents.BusyChanged += () =>
        {
            UpdateChatAvailability();
        };
        ChatArea.AddHandler(DragDrop.DragOverEvent, (_, e) => AttachmentArea.HandleDragOver(e));
        ChatArea.AddHandler(DragDrop.DropEvent, (_, e) => AttachmentArea.HandleDrop(e));
    }

    private void RestoreDocuments(IEnumerable<DocumentAttachment>? documents)
    {
        _restoringAttachments = true;
        try { Documents.Restore(documents); }
        finally { _restoringAttachments = false; }
    }
}

using System.ComponentModel;
using TalkBuddy.Models;

namespace TalkBuddy.ViewModels;

public class ChatBubbleVM : INotifyPropertyChanged
{
    public MessageRole Role      { get; init; }
    public DateTime Timestamp    { get; init; } = DateTime.Now;

    private string _content = "";
    public string Content
    {
        get => _content;
        set { _content = value; OnPropertyChanged(nameof(Content)); }
    }

    private bool _isStreaming;
    public bool IsStreaming
    {
        get => _isStreaming;
        set { _isStreaming = value; OnPropertyChanged(nameof(IsStreaming)); }
    }

    private bool _isStopped;
    public bool IsStopped
    {
        get => _isStopped;
        set { _isStopped = value; OnPropertyChanged(nameof(IsStopped)); }
    }

    private string _thinkingContent = "";
    public string ThinkingContent
    {
        get => _thinkingContent;
        set { _thinkingContent = value; OnPropertyChanged(nameof(ThinkingContent)); }
    }

    /// <summary>True for a message that just happened (not one loaded from the journal): it animates in once.</summary>
    public bool Arrives { get; set; }

    public bool IsUser        => Role == MessageRole.User;
    public bool IsAssistant   => Role == MessageRole.Assistant;
    public bool IsToolActivity { get; init; }

    private string _failureMessage = "";
    public string FailureMessage
    {
        get => _failureMessage;
        set { _failureMessage = value; OnPropertyChanged(nameof(FailureMessage)); }
    }

    private string _progressText = "Waiting for a reply…";
    public string ProgressText
    {
        get => _progressText;
        set { _progressText = value; OnPropertyChanged(nameof(ProgressText)); }
    }

    private bool _canRetry;
    public bool CanRetry
    {
        get => _canRetry;
        set
        {
            if (_canRetry == value) return;
            _canRetry = value;
            OnPropertyChanged(nameof(CanRetry));
        }
    }

    private bool _isLatestUser;
    public bool IsLatestUser
    {
        get => _isLatestUser;
        set { _isLatestUser = value; OnPropertyChanged(nameof(IsLatestUser)); }
    }

    public event Action? RetryRequested;
    public void RequestRetry() { if (CanRetry) RetryRequested?.Invoke(); }
    public event Action<string>? EditRequested;
    public void RequestEdit(string text) { if (CanRetry && !string.IsNullOrWhiteSpace(text)) EditRequested?.Invoke(text); }

    // True only for the single most recent assistant bubble eligible for Regenerate,
    // set/cleared by MainWindow.RefreshBubbleActions, never by the bubble itself.
    private bool _canRegenerate;
    public bool CanRegenerate
    {
        get => _canRegenerate;
        set
        {
            if (_canRegenerate == value) return;
            _canRegenerate = value;
            OnPropertyChanged(nameof(CanRegenerate));
        }
    }

    /// <summary>Raised when the user clicks the inline ↺ Regenerate icon on this bubble.</summary>
    public event Action? RegenerateRequested;

    private bool _isSpeakingAloud;
    /// <summary>TalkBuddy is reading this reply aloud right now (its "listen" becomes "stop").</summary>
    public bool IsSpeakingAloud
    {
        get => _isSpeakingAloud;
        set { if (_isSpeakingAloud == value) return; _isSpeakingAloud = value; OnPropertyChanged(nameof(IsSpeakingAloud)); }
    }
    public void RequestRegenerate() => RegenerateRequested?.Invoke();

    private Avalonia.Media.Imaging.Bitmap? _picture;
    /// <summary>A picture in this reply (painted in the chat), or its live preview while painting.</summary>
    public Avalonia.Media.Imaging.Bitmap? Picture
    {
        get => _picture;
        set { _picture = value; OnPropertyChanged(nameof(Picture)); }
    }

    /// <summary>Where the finished picture is saved (opened by clicking it).</summary>
    public string? ImagePath { get; set; }

    /// <summary>Pictures the person showed the model with this message (TalkBuddy's copies).</summary>
    public IReadOnlyList<string>? UserPictures { get; set; }

    private string _toolSummary = "";
    public string ToolSummary
    {
        get => _toolSummary;
        set { _toolSummary = value; OnPropertyChanged(nameof(ToolSummary)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

using System;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;
using TalkBuddy.Views;

namespace TalkBuddy.Controls;

public partial class ChatBubble : UserControl
{
    private ChatBubbleVM? _vm;
    private DispatcherTimer? _blinkTimer;
    private DispatcherTimer? _thinkTimer;
    private bool _blinkState;
    private bool _isDetached;
    private bool _editing;

    public ChatBubble()
    {
        InitializeComponent();
        PictureFrame.ContextMenu = PictureMenu(() => _vm?.ImagePath);
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) =>
        {
            _isDetached = false;
            if (_vm is { IsToolActivity: false }) UpdateBubbleState();
            // A message that just happened settles in once: your note rises from the composer,
            // the reply fades up a beat later. Journal loads appear instantly.
            if (_vm is { Arrives: true } vm)
            {
                vm.Arrives = false;
                _ = vm.IsUser ? Motion.Rise(this, 18, 360) : Motion.Rise(this, 10, 420, 110);
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _isDetached = true;
            StopAllAnimations();
        };
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        StopAllAnimations();
        _editing = false;
        UserEditPanel.IsVisible = false;
        UserText.IsVisible = true;
        _vm = DataContext as ChatBubbleVM;
        if (_vm is null)
        {
            ToolPill.IsVisible = false;
            UserBubble.IsVisible = false;
            UserContainer.IsVisible = false;
            AssistantContainer.IsVisible = false;
            return;
        }

        _vm.PropertyChanged += OnVmPropertyChanged;

        if (_vm.IsToolActivity)
        {
            ToolPill.IsVisible           = true;
            UserBubble.IsVisible         = false;
            UserContainer.IsVisible      = false;
            AssistantContainer.IsVisible = false;
            ShowToolSummary(_vm.ToolSummary);
            return;
        }

        // Reset the pill in case this control is ever rebound from a tool-activity VM,
        // the branches must stay symmetric or a recycled control shows stale state.
        ToolPill.IsVisible = false;
        var isUser = _vm.Role == MessageRole.User;
        UserBubble.IsVisible         = isUser;
        UserContainer.IsVisible      = isUser;
        AssistantContainer.IsVisible = !isUser;

        UpdateText();
        UpdateThinking();
        UpdatePicture();
        UpdateBubbleState();
    }

    private void UpdatePicture()
    {
        var picture = _vm?.Picture;
        PictureImage.Source = picture;
        PictureFrame.IsVisible = picture is not null;
        UpdateUserPictures();
    }

    /// <summary>The person's pictures, small, above their words. A missing file is left out.</summary>
    private void UpdateUserPictures()
    {
        foreach (var old in UserPicturesPanel.Children.OfType<Border>())
            if (old.Child is Image { Source: Avalonia.Media.Imaging.Bitmap b }) { ((Image)old.Child).Source = null; b.Dispose(); }
        UserPicturesPanel.Children.Clear();
        var paths = _vm is { Role: MessageRole.User, UserPictures: { Count: > 0 } list } ? list : [];
        foreach (var path in paths)
        {
            Avalonia.Media.Imaging.Bitmap? bitmap = null;
            try { if (System.IO.File.Exists(path)) { using var s = System.IO.File.OpenRead(path); bitmap = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(s, 480); } }
            catch { }
            if (bitmap is null) continue;
            var frame = new Border
            {
                CornerRadius = new Avalonia.CornerRadius(10), ClipToBounds = true, Margin = new Avalonia.Thickness(3),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Child = new Image { Source = bitmap, MaxWidth = paths.Count == 1 ? 320 : 180, MaxHeight = paths.Count == 1 ? 260 : 150, Stretch = Avalonia.Media.Stretch.Uniform },
            };
            ToolTip.SetTip(frame, "Open the picture (right-click for its folder)");
            frame.PointerPressed += (_, e) => { if (IsLeftClick(e)) OpenFile(path); };
            frame.ContextMenu = PictureMenu(() => path);
            UserPicturesPanel.Children.Add(frame);
        }
        bool hasWords = !string.IsNullOrEmpty(_vm?.Content);
        UserPicturesPanel.IsVisible = UserPicturesPanel.Children.Count > 0;
        // The pictures' own 3-pixel gaps cancel out at the bubble's edges, so a lone picture sits evenly in it
        UserPicturesPanel.Margin = new Avalonia.Thickness(-3, -1, -3, hasWords ? 3 : -3);
        UserText.IsVisible = hasWords || UserPicturesPanel.Children.Count == 0;
    }

    // A chat picture opens in the picture viewer; a saved chat naming any other kind of file opens nothing
    private static readonly HashSet<string> PictureTypes = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif" };

    private static void OpenFile(string path)
    {
        if (!PictureTypes.Contains(System.IO.Path.GetExtension(path)) || !System.IO.File.Exists(path)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { }
    }

    /// <summary>A right-click also presses the pointer: only the left button opens a picture.</summary>
    private static bool IsLeftClick(PointerPressedEventArgs e) =>
        e.GetCurrentPoint(e.Source as Avalonia.Visual).Properties.IsLeftButtonPressed;

    /// <summary>
    /// Right-click on a picture in the chat: open it, or show it in its folder. Nothing opens while the picture is
    /// still painting (no file yet) or once its file has gone.
    /// </summary>
    internal static ContextMenu PictureMenu(Func<string?> pathOf)
    {
        var open = new MenuItem { Header = "Open the picture" };
        open.Click += (_, _) => { if (pathOf() is { } path) OpenFile(path); };
        var show = new MenuItem { Header = "Show in folder" };
        show.Click += (_, _) => { if (pathOf() is { } path) FileLocation.Show(path); };
        var menu = new ContextMenu { Items = { open, show } };
        menu.Opening += (_, e) => e.Cancel = pathOf() is not { Length: > 0 } path || !System.IO.File.Exists(path);
        return menu;
    }

    private void PictureFrame_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var path = _vm?.ImagePath;
        if (!IsLeftClick(e) || string.IsNullOrEmpty(path)) return;
        OpenFile(path);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        void Update()
        {
            if (!ReferenceEquals(sender, _vm)) return;
            if (_vm?.IsToolActivity == true)
            {
                if (e.PropertyName == nameof(ChatBubbleVM.ToolSummary))
                    ShowToolSummary(_vm.ToolSummary);
                return;
            }

            if (e.PropertyName == nameof(ChatBubbleVM.Content))
            {
                UpdateText();
                UpdateBubbleState();
            }
            else if (e.PropertyName == nameof(ChatBubbleVM.ThinkingContent))
                UpdateThinking();
            else if (e.PropertyName == nameof(ChatBubbleVM.Picture))
                UpdatePicture();
            else if (e.PropertyName is nameof(ChatBubbleVM.IsStreaming) or nameof(ChatBubbleVM.IsStopped)
                                        or nameof(ChatBubbleVM.CanRegenerate) or nameof(ChatBubbleVM.CanRetry)
                                        or nameof(ChatBubbleVM.IsLatestUser) or nameof(ChatBubbleVM.IsSpeakingAloud)
                                        or nameof(ChatBubbleVM.FailureMessage) or nameof(ChatBubbleVM.ProgressText))
                UpdateBubbleState();
        }

        if (Dispatcher.UIThread.CheckAccess()) Update();
        else Dispatcher.UIThread.Post(Update);
    }

    private void UpdateText()
    {
        if (_vm is null) return;
        var content = _vm.Content ?? "";
        UserText.Text      = content;
        MarkdownLite.Render(AssistantText, content);
        AssistantText.IsVisible = !string.IsNullOrEmpty(content);
    }

    /// <summary>
    /// Tool pills arrive as "🔧 read_file…", "✅ read_file: notes.txt", "📖 Reading notes.txt…" and so
    /// on. The leading emoji becomes a line icon (wrench, check, lock, warning, cross) and the words
    /// stay, so no emoji ever shows in the pill. Any other leading symbol counts as work in progress.
    /// </summary>
    private void ShowToolSummary(string? summary)
    {
        summary ??= "";
        var first = System.Globalization.StringInfo.GetNextTextElement(summary);
        string key = first.TrimEnd('️') switch
        {
            "✅" or "✔" or "✓" => "IconCheck",
            "🔒" => "IconLockSmall",
            "❌" or "⚠" or "⛔" => "IconInfo",
            "🚫" or "⚪" => "IconX",
            "" => "",
            _ when System.Globalization.CharUnicodeInfo.GetUnicodeCategory(first, 0)
                   is System.Globalization.UnicodeCategory.OtherSymbol => "IconWrench",
            _ => "",
        };
        if (key.Length > 0) summary = summary[first.Length..].TrimStart();
        ToolPillIcon.Data = key.Length > 0 ? this.FindResource(key) as Avalonia.Media.Geometry : null;
        ToolPillIcon.IsVisible = key.Length > 0;
        ToolPillText.Text = summary;
        ToolTip.SetTip(ToolPill, summary);
    }

    private void UpdateThinking()
    {
        if (_vm is null) return;
        var hasThink = !string.IsNullOrEmpty(_vm.ThinkingContent);
        ThinkPill.IsVisible = hasThink;
        ThinkBlock.Text = _vm.ThinkingContent ?? "";
    }

    private async void CopyBubble_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(_vm.Content);

        // Brief "copied" confirmation on the inline icon: the context-menu Copy has no
        // equivalent feedback today, but the icon button is the one users will watch.
        if (sender == CopyActionBtn)
        {
            CopyActionBtn.Content = "copied";
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            timer.Tick += (_, _) => { CopyActionBtn.Content = "copy"; timer.Stop(); };
            timer.Start();
        }
    }

    private void RegenerateActionBtn_Click(object? sender, RoutedEventArgs e) => _vm?.RequestRegenerate();
    private void RetryUserBtn_Click(object? sender, RoutedEventArgs e) => _vm?.RequestRetry();
    private void EditUserBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm?.CanRetry != true) return;
        _editing = true;
        UserEditText.Text = _vm.Content;
        UserEditPanel.IsVisible = true;
        UserText.IsVisible = false;
        UpdateBubbleState();
        UserEditText.Focus();
    }
    private void CancelEditBtn_Click(object? sender, RoutedEventArgs e)
    {
        _editing = false; UserEditPanel.IsVisible = false; UserText.IsVisible = true;
        UpdateBubbleState();
    }
    private void SendEditBtn_Click(object? sender, RoutedEventArgs e) => _vm?.RequestEdit(UserEditText.Text?.Trim() ?? "");
    private void UserEditText_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (SendEditBtn is not null) SendEditBtn.IsEnabled = _vm?.CanRetry == true && !string.IsNullOrWhiteSpace(UserEditText.Text);
    }

    private void RememberBubble_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsToolActivity || _vm.IsStreaming || string.IsNullOrWhiteSpace(_vm.Content)) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var selected = _vm.IsUser ? UserText.SelectedText : AssistantText.SelectedText;
        var draft = string.IsNullOrWhiteSpace(selected) ? _vm.Content : selected;
        // The main window's Memory window (one, beside the chat) and store (isolated in tests),
        // never a hard-coded %AppData% one.
        if (owner is MainWindow main) { main.OpenMemory(draft); return; }
        Helpers.ToolWindows.Show(new NotesWindow(new NotesStore(), draft), owner);
    }

    // Reading aloud lives in the main window (one voice for the whole chat).
    private void ListenBubble_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsStreaming || string.IsNullOrWhiteSpace(_vm.Content)) return;
        if (TopLevel.GetTopLevel(this) is MainWindow main) main.ListenTo(_vm);
    }

    private void ThinkToggle_Click(object? sender, RoutedEventArgs e)
    {
        var expanded = ThinkContent.IsVisible;
        ThinkContent.IsVisible = !expanded;
        ThinkArrow.RenderTransform = new Avalonia.Media.RotateTransform(expanded ? -90 : 0);   // right when closed, down when open
    }

    private void UpdateBubbleState()
    {
        if (_vm is null) return;
        if (_isDetached) { StopAllAnimations(); return; }
        UserActionRow.IsVisible = _vm.IsUser && !_editing;
        EditUserBtn.IsVisible = _vm.IsUser && _vm.IsLatestUser;
        RetryUserBtn.IsVisible = _vm.IsUser && _vm.IsLatestUser;
        EditUserBtn.IsEnabled = _vm.CanRetry;
        RetryUserBtn.IsEnabled = _vm.CanRetry;
        SendEditBtn.IsEnabled = _vm.CanRetry && !string.IsNullOrWhiteSpace(UserEditText.Text);
        FailurePanel.IsVisible = !string.IsNullOrWhiteSpace(_vm.FailureMessage);
        FailureText.Text = _vm.FailureMessage;
        WaitingText.Text = _vm.ProgressText;

        var isThinking = _vm.IsStreaming && string.IsNullOrEmpty(_vm.Content);
        var isStreaming = _vm.IsStreaming && !string.IsNullOrEmpty(_vm.Content);

        if (isThinking)
        {
            if (_thinkTimer is null)
            {
                StopAllAnimations();
                StartThinkingAnimation();
            }
            ThinkingDots.IsVisible = true;
            BlinkRect.IsVisible    = false;
            StoppedTag.IsVisible   = false;
        }
        else if (isStreaming)
        {
            // Content updates must not restart the cursor's 500 ms blink cycle.
            if (_blinkTimer is null)
            {
                StopAllAnimations();
                BlinkRect.IsVisible = true;
                StartBlinkAnimation();
            }
            ThinkingDots.IsVisible = false;
            StoppedTag.IsVisible   = false;
        }
        else
        {
            StopAllAnimations();
            ThinkingDots.IsVisible = false;
            BlinkRect.IsVisible    = false;
            StoppedTag.IsVisible   = _vm.IsStopped;
        }

        // Action row appears once a reply has actually finished: not mid-stream, and
        // not on an empty bubble. Regenerate is further gated to the one bubble MainWindow
        // has flagged as CanRegenerate (only ever the most recent assistant reply).
        var hasText = !string.IsNullOrEmpty(_vm.Content);
        var showActions = !_vm.IsStreaming && (hasText || !string.IsNullOrWhiteSpace(_vm.FailureMessage));
        ActionRow.IsVisible           = showActions;
        CopyActionBtn.IsVisible       = hasText;
        RememberActionBtn.IsVisible   = hasText;
        ListenActionBtn.IsVisible     = hasText && _vm.Picture is null;
        ListenActionBtn.Content       = _vm.IsSpeakingAloud ? "stop" : "listen";
        ToolTip.SetTip(ListenActionBtn, _vm.IsSpeakingAloud ? "Stop reading aloud" : "Read this reply aloud");
        RegenerateActionBtn.IsVisible = showActions && _vm.CanRegenerate;
        RegenerateActionBtn.Content = "try again";
        RememberAssistantMenu.IsEnabled = showActions && hasText;
    }

    private void StartBlinkAnimation()
    {
        _blinkState  = true;
        _blinkTimer  = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _blinkTimer.Tick += (_, _) =>
        {
            _blinkState = !_blinkState;
            BlinkRect.Opacity = _blinkState ? 1 : 0;
        };
        _blinkTimer.Start();
    }

    private void StartThinkingAnimation()
    {
        double[] peakTimes = [0.2, 0.65, 1.05];
        var dots = new[] { Dot1, Dot2, Dot3 };
        var sw = Stopwatch.StartNew();

        _thinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _thinkTimer.Tick += (_, _) =>
        {
            var t = sw.Elapsed.TotalSeconds % 1.5;
            for (int i = 0; i < 3; i++)
            {
                var dist = Math.Abs(t - peakTimes[i]);
                dots[i].Opacity = dist < 0.25 ? 0.25 + 0.75 * (1 - dist / 0.25) : 0.25;
            }
        };
        _thinkTimer.Start();
    }

    private void StopAllAnimations()
    {
        _blinkTimer?.Stop();
        _blinkTimer = null;
        BlinkRect.IsVisible = false;
        BlinkRect.Opacity = 1;

        _thinkTimer?.Stop();
        _thinkTimer = null;
    }
}

using System;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Models;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Controls;

public partial class ChatBubble : UserControl
{
    private ChatBubbleVM? _vm;
    private DispatcherTimer? _blinkTimer;
    private DispatcherTimer? _thinkTimer;
    private bool _blinkState;

    public ChatBubble()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        _vm = DataContext as ChatBubbleVM;
        if (_vm is null) return;

        _vm.PropertyChanged += OnVmPropertyChanged;

        if (_vm.IsToolActivity)
        {
            ToolPill.IsVisible           = true;
            UserBubble.IsVisible         = false;
            AssistantContainer.IsVisible = false;
            ToolPillText.Text            = _vm.ToolSummary;
            return;
        }

        // Reset the pill in case this control is ever rebound from a tool-activity VM —
        // the branches must stay symmetric or a recycled control shows stale state.
        ToolPill.IsVisible = false;
        var isUser = _vm.Role == MessageRole.User;
        UserBubble.IsVisible         = isUser;
        AssistantContainer.IsVisible = !isUser;

        UpdateText();
        UpdateThinking();
        UpdateBubbleState();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_vm?.IsToolActivity == true)
            {
                if (e.PropertyName == nameof(ChatBubbleVM.ToolSummary))
                    ToolPillText.Text = _vm.ToolSummary;
                return;
            }

            if (e.PropertyName == nameof(ChatBubbleVM.Content))
            {
                UpdateText();
                UpdateBubbleState();
            }
            else if (e.PropertyName == nameof(ChatBubbleVM.ThinkingContent))
                UpdateThinking();
            else if (e.PropertyName is nameof(ChatBubbleVM.IsStreaming) or nameof(ChatBubbleVM.IsStopped)
                                        or nameof(ChatBubbleVM.CanRegenerate))
                UpdateBubbleState();
        });
    }

    private void UpdateText()
    {
        if (_vm is null) return;
        var content = _vm.Content ?? "";
        UserText.Text      = content;
        AssistantText.Text = content;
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

        // Brief "copied" confirmation on the inline icon — the context-menu Copy has no
        // equivalent feedback today, but the icon button is the one users will watch.
        if (sender == CopyActionBtn)
        {
            CopyActionBtn.Content = "✅";
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            timer.Tick += (_, _) => { CopyActionBtn.Content = "📋"; timer.Stop(); };
            timer.Start();
        }
    }

    private void RegenerateActionBtn_Click(object? sender, RoutedEventArgs e) => _vm?.RequestRegenerate();

    private void ThinkToggle_Click(object? sender, RoutedEventArgs e)
    {
        var expanded = ThinkContent.IsVisible;
        ThinkContent.IsVisible = !expanded;
        ThinkArrow.Text = expanded ? " ▸" : " ▾";
    }

    private void UpdateBubbleState()
    {
        if (_vm is null) return;

        var isThinking = _vm.IsStreaming && string.IsNullOrEmpty(_vm.Content);
        var isStreaming = _vm.IsStreaming && !string.IsNullOrEmpty(_vm.Content);

        StopAllAnimations();

        if (isThinking)
        {
            ThinkingDots.IsVisible = true;
            BlinkRect.IsVisible    = false;
            StoppedTag.IsVisible   = false;
            StartThinkingAnimation();
        }
        else if (isStreaming)
        {
            ThinkingDots.IsVisible = false;
            BlinkRect.IsVisible    = true;
            StoppedTag.IsVisible   = false;
            StartBlinkAnimation();
        }
        else
        {
            ThinkingDots.IsVisible = false;
            BlinkRect.IsVisible    = false;
            StoppedTag.IsVisible   = _vm.IsStopped;
        }

        // Action row appears once a reply has actually finished — not mid-stream, and
        // not on an empty bubble. Regenerate is further gated to the one bubble MainWindow
        // has flagged as CanRegenerate (only ever the most recent assistant reply).
        var showActions = !_vm.IsStreaming && !string.IsNullOrEmpty(_vm.Content);
        ActionRow.IsVisible           = showActions;
        RegenerateActionBtn.IsVisible = showActions && _vm.CanRegenerate;
    }

    private void StartBlinkAnimation()
    {
        _blinkState  = true;
        _blinkTimer  = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _blinkTimer.Tick += (_, _) =>
        {
            _blinkState = !_blinkState;
            BlinkRect.IsVisible = _blinkState;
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

        _thinkTimer?.Stop();
        _thinkTimer = null;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;

namespace TalkBuddy.Views;

// Hearth layout behaviour for the main window: the soul's presence (orb, name, status line and
// the "Talking with ... using ..." popup), the journal / slim dot rail, the empty-state greeting,
// the "/" command palette and the More menu. The chat logic itself lives in the other partials;
// this file only presents it.
public partial class MainWindow
{
    private const int RailLimit = 9;
    private OrbColors _soulColors = SoulColors.Amber;
    private string _contextText = "";

    private void InitHearth()
    {
        var v = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = v is null ? "" : $"v{v.Major}.{v.Minor}.{v.Build}";

        _bobbles.CollectionChanged += (_, _) => UpdateEmptyState();
        _allConvos.CollectionChanged += (_, _) => RefreshRail();
        ConvoList.SelectionChanged += (_, _) => RefreshRail();
        // A shorter window shows fewer dots, so they never run under the feature dock
        RailTop.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 8) RefreshRail(); };

        // Popup content lives in its own visual root, so close the menus from their content.
        if (MorePopup.Child is Control more)
            more.AddHandler(Button.ClickEvent, (_, _) => MorePopup.IsOpen = false, RoutingStrategies.Bubble, handledEventsToo: true);
        if (CommandPopup.Child is Control commands)
            commands.AddHandler(Button.ClickEvent, (_, _) => { CommandPopup.IsOpen = false; ClearSlashCommand(); },
                RoutingStrategies.Bubble, handledEventsToo: true);
        if (PresencePopup.Child is Control presence)
            presence.AddHandler(Button.ClickEvent, (s, e) =>
            {
                // Choosing a soul or model opens its picker window; close the card first.
                if (e.Source is Visual src && (IsWithin(src, SoulPickerBtn) || IsWithin(src, ModelPickerBtn)))
                    PresencePopup.IsOpen = false;
            }, RoutingStrategies.Bubble, handledEventsToo: true);

        ApplyJournalMode();
        ApplyAnimationSetting();
        UpdateEmptyState();
        SetGreeting(SoulNameText.Text ?? "TalkBuddy");
        Opened += (_, _) => Kindle();

        // The command bar warms up in the soul's colour while you're typing in it.
        InputBox.GotFocus += (_, _) => GlowComposer(true);
        InputBox.LostFocus += (_, _) => GlowComposer(false);
    }

    private void GlowComposer(bool on)
    {
        if (Motion.Enabled && Composer.Transitions is null)
            Composer.Transitions =
            [
                new Avalonia.Animation.BrushTransition { Property = Avalonia.Controls.Border.BorderBrushProperty, Duration = TimeSpan.FromMilliseconds(220) },
                new Avalonia.Animation.BoxShadowsTransition { Property = Avalonia.Controls.Border.BoxShadowProperty, Duration = TimeSpan.FromMilliseconds(320) },
            ];
        var c = _soulColors.Edge;
        Composer.BorderBrush = on
            ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x8C, c.R, c.G, c.B))
            : (Avalonia.Media.IBrush?)this.FindResource("GlassEdge");
        Composer.BoxShadow = on
            ? Avalonia.Media.BoxShadows.Parse($"0 18 50 0 #80000000, 0 0 26 0 #{0x40:X2}{c.R:X2}{c.G:X2}{c.B:X2}")
            : Avalonia.Media.BoxShadows.Parse("0 18 50 0 #80000000");
    }

    /// <summary>
    /// The launch moment, once: the orb kindles from a spark, its light spreads into the room,
    /// then the greeting, the suggestions and the command bar settle in after it.
    /// </summary>
    private void Kindle()
    {
        if (!Motion.Enabled) return;
        if (EmptyState.IsVisible)
        {
            _ = Motion.Kindle(BigOrb);
            _ = Motion.Rise(GreetingText, 14, 520, 380);
            _ = Motion.Rise(SuggestionList, 10, 480, 620);
        }
        _ = Motion.Rise(Composer, 16, 520, 760);
    }

    private static bool IsWithin(Visual v, Visual ancestor)
    {
        for (Visual? cur = v; cur is not null; cur = Avalonia.VisualTree.VisualExtensions.GetVisualParent(cur))
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    // ── Presence ────────────────────────────────────────────────────────────

    /// <summary>"TalkBuddy Default" reads as just "TalkBuddy" in the interface.</summary>
    private static string DisplaySoulName(string name) =>
        name.EndsWith(" Default", StringComparison.OrdinalIgnoreCase) ? name[..^" Default".Length] : name;

    private void ApplySoulLook(SoulPreset soul)
    {
        var previous = _soulColors;
        _soulColors = SoulColors.For(soul);
        if (IsVisible && !Equals(previous, _soulColors))
            _ = Motion.Pulse(EmptyState.IsVisible ? BigOrb : HeaderOrb);
        foreach (var orb in new[] { HeaderOrb, BigOrb, ChipOrb })
        {
            orb.Core = _soulColors.Core;
            orb.Edge = _soulColors.Edge;
            orb.Deep = _soulColors.Deep;
        }
        ComposerDot.Fill = _soulColors.EdgeBrush;
        Ambient.Glow = _soulColors.Edge;
        Ambient.Core = _soulColors.Core;
        var name = DisplaySoulName(soul.Name);
        SoulNameText.Text = name;
        SoulChipText.Text = name;
        PinText.Text = $"Always use this model with {name}";
        SetGreeting(name);
    }

    private void SetGreeting(string soulName)
    {
        var h = DateTime.Now.Hour;
        // Late at night the greeting gets a little softer (some of us do our best talking then).
        GreetingText.Text = h < 5
            ? $"Still up? I'm {soulName}, and I'm here whenever you're ready to talk."
            : $"{(h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening")}. I'm {soulName}, here whenever you're ready to talk.";
    }

    private void SetPresenceMood(OrbMood mood)
    {
        HeaderOrb.Mood = mood;
        BigOrb.Mood = mood;
        Ambient.Mood = mood;
        ReadyText.Text = mood switch { OrbMood.Thinking => "Thinking", OrbMood.Speaking => "Writing", _ => "Ready" };
        ChatContextLabel.Text = mood switch
        {
            OrbMood.Thinking => "thinking...",
            OrbMood.Speaking => "writing...",
            _ => _contextText,
        };
    }

    private void ApplyAnimationSetting()
    {
        App.ApplyMotion(_settings.GentleAnimations);
        HeaderOrb.Animate = _settings.GentleAnimations;
        BigOrb.Animate = _settings.GentleAnimations;
        Ambient.Animate = _settings.GentleAnimations;
    }

    private void PresenceBtn_Click(object? sender, RoutedEventArgs e) => PresencePopup.IsOpen = !PresencePopup.IsOpen;

    private void MoreBtn_Click(object? sender, RoutedEventArgs e) => MorePopup.IsOpen = !MorePopup.IsOpen;

    // ── Empty state ─────────────────────────────────────────────────────────

    private void UpdateEmptyState()
    {
        bool empty = _bobbles.Count == 0;
        EmptyState.IsVisible = empty;
        HeaderOrb.IsVisible = !empty;   // the big orb takes its place on an empty page
        // The room's light gathers around whichever orb is showing: centre stage on an empty
        // page, up by the header once the conversation starts.
        Ambient.LightFocus = empty ? new Point(0.5, 0.34) : new Point(0.5, -0.05);
    }

    private void Suggestion_Click(object? sender, RoutedEventArgs e)
    {
        // Stage the starter text for the person to finish; never sends by itself.
        if (sender is Button { Tag: string text } && TryUseStarterPrompt(text))
        {
            InputBox.Focus();
            InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
        }
    }

    // ── Journal and the slim dot rail ───────────────────────────────────────

    private void ApplyJournalMode()
    {
        bool simplified = _settings.SimplifiedMode;
        SidebarBorder.IsVisible = !simplified && _settings.JournalOpen;
        JournalRail.IsVisible = !simplified && !_settings.JournalOpen;
        // Pictures and Settings live in the feature dock beside the journal; with no sidebar (Simple view) the header keeps them
        ImageGenBtn.IsVisible = simplified;
        HeaderSettingsBtn.IsVisible = simplified;
        RefreshRail();
    }

    private void JournalHideBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.JournalOpen = false;
        _saveSettings();
        ApplyJournalMode();
    }

    private void JournalOpenBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.JournalOpen = true;
        if (_settings.SimplifiedMode)
        {
            _settings.SimplifiedMode = false;
            ApplySimplifiedMode(false);
        }
        _saveSettings();
        ApplyJournalMode();
    }

    /// <summary>Groups for the rail's day gaps, from the journal's date labels ("14:32" means today).</summary>
    private static string DayGroup(string dateLabel) =>
        dateLabel.Contains(':') ? "Today" : dateLabel;

    private void RefreshRail()
    {
        if (!JournalRail.IsVisible) return;
        var items = _allConvos.ToList();
        var dots = new List<RailDotVM>();
        string? prev = null;
        // Above the dots: the journal and new-chat buttons and the rule (about 125 px); below: the +N button (44) and
        // room for a couple of day gaps. Each dot is 26 px tall.
        int limit = RailTop.Bounds.Height > 0 ? Math.Clamp((int)((RailTop.Bounds.Height - 125 - 44 - 20) / 26), 2, RailLimit) : RailLimit;
        for (int i = 0; i < Math.Min(limit, items.Count); i++)
        {
            var c = items[i];
            bool current = _currentConvo is not null && c.Id == _currentConvo.Id;
            var day = DayGroup(c.DateLabel);
            var soul = string.IsNullOrEmpty(c.SoulName) ? "" : " · " + DisplaySoulName(c.SoulName);
            dots.Add(new RailDotVM(c, c.Title, day + soul, c.SoulBrush,
                current ? 15 : 10, current ? 2.5 : 0,
                new Thickness(0, prev is not null && prev != day ? 10 : 0, 0, 0)));
            prev = day;
        }
        RailDots.ItemsSource = dots;
        RailMoreBtn.IsVisible = items.Count > limit;
        RailMoreText.Text = "+" + Math.Max(0, items.Count - limit);
    }

    private void RailDot_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RailDotVM dot }) return;
        if (!_filteredConvos.Contains(dot.Item)) ConvoSearch.Text = "";
        ConvoList.SelectedItem = dot.Item;   // the journal's own selection handler loads it
    }

    // ── "/" commands ────────────────────────────────────────────────────────

    private void CommandBtn_Click(object? sender, RoutedEventArgs e) => CommandPopup.IsOpen = !CommandPopup.IsOpen;

    private void InputBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var text = InputBox.Text ?? "";
        if (text == "/") CommandPopup.IsOpen = true;
        else if (CommandPopup.IsOpen && (!text.StartsWith('/') || text.Contains(' '))) CommandPopup.IsOpen = false;   // "/picture a fox": typing the description
        RefreshSendButton();   // a command can be sent with no chat model
    }

    /// <summary>"/picture" from the menu: start the command in the composer so the person types what to paint.</summary>
    private void PictureCommandBtn_Click(object? sender, RoutedEventArgs e)
    {
        // The menu clears a typed "/" after any click, so fill the composer once that has run.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            InputBox.Text = "/picture ";
            InputBox.CaretIndex = InputBox.Text.Length;
            InputBox.Focus();
        });
    }

    private void ClearSlashCommand()
    {
        if ((InputBox.Text ?? "").StartsWith('/')) InputBox.Text = "";
    }
}

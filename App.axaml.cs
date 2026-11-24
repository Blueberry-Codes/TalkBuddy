using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Views;

namespace TalkBuddy;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var settings = AppSettings.Load();
        ApplyFontSize(settings.ChatFontSize);
        ApplyTheme(settings.ThemeName);
        ApplyMotion(settings.GentleAnimations);
        RegisterMotionHandlers();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    // ── Motion ──────────────────────────────────────────────────────────────
    // Gentle Animations on: hover/press transitions are added app-wide and popups bloom open.
    // Off: the transition styles are removed and every Motion helper returns immediately.

    private static readonly StyleInclude MotionStyles = new(new Uri("avares://TalkBuddy/"))
    {
        Source = new Uri("avares://TalkBuddy/Controls/MotionStyles.axaml"),
    };

    public static void ApplyMotion(bool on)
    {
        Motion.Enabled = on;
        if (Current is null) return;
        bool has = Current.Styles.Contains(MotionStyles);
        if (on && !has) Current.Styles.Add(MotionStyles);
        else if (!on && has) Current.Styles.Remove(MotionStyles);
    }

    private static bool _motionHandlers;

    /// <summary>Menus, context menus and popup cards (Border.bloom) open with a short bloom.</summary>
    private static void RegisterMotionHandlers()
    {
        if (_motionHandlers) return;
        _motionHandlers = true;
        Control.LoadedEvent.AddClassHandler<Border>((b, e) =>
        {
            if (b.Classes.Contains("bloom")) _ = Motion.Bloom(b);
        });
        Control.LoadedEvent.AddClassHandler<MenuFlyoutPresenter>((m, e) => _ = Motion.Bloom(m, 0.97, -4, 150));
        Control.LoadedEvent.AddClassHandler<ContextMenu>((m, e) => _ = Motion.Bloom(m, 0.97, -4, 150));
        Control.LoadedEvent.AddClassHandler<ToolTip>((t, e) => _ = Motion.FadeIn(t, 120));
    }

    private static int _chatFontPx = 14;
    private static double _replyScale = 1.0;

    public static void ApplyFontSize(int px)
    {
        if (Current is null) return;
        _chatFontPx = px;
        Current.Resources["ChatFontSize"] = (double)px;
        // Replies can be set a little larger than the interface (Hearth's letter style).
        Current.Resources["ReplyFontSize"] = Math.Round(px * _replyScale);
    }

    public static void ApplyTheme(string name)
    {
        if (Current is null) return;

        Current.RequestedThemeVariant = name == "Banana" ? ThemeVariant.Light : ThemeVariant.Dark;

        Action<IResourceDictionary> apply = name switch
        {
            "Banana"       => ApplyBanana,
            "Boujee"       => ApplyBoujee,
            "Cyberpunk"    => ApplyCyberpunk,
            "Opulent"      => ApplyOpulent,
            "HighContrast" => ApplyHighContrast,
            "Obsidian"     => ApplyObsidian,
            "Dark"         => ApplyDark,
            _              => ApplyHearth,
        };
        apply(Current.Resources);
        ApplyLayoutTokens(Current.Resources, name is "Dark" or "Banana" or "Boujee" or "Cyberpunk" or "Opulent" or "HighContrast" or "Obsidian" ? name : "Hearth");
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static void B(IResourceDictionary r, string key, string hex)
        => r[key] = new SolidColorBrush(Color.Parse(hex));

    // ── Dark (default) ──────────────────────────────────────────────────────

    private static void ApplyDark(IResourceDictionary r)
    {
        B(r, "AppBg",     "#060A12");
        B(r, "ChromeBg",  "#0D1526");
        B(r, "SidebarBg", "#0A1020");
        B(r, "PanelBg",   "#0D1526");
        B(r, "InputBg",   "#131D30");

        B(r, "ChromeBorder", "#1A2744");
        B(r, "CardBorder",   "#5B9CF6");

        B(r, "TextPrimary", "#CCD6F6");
        B(r, "TextMuted",   "#6B7FA3");
        B(r, "TextFaint",   "#3A4A6A");
        B(r, "TextAccent",  "#7EB8F7");

        B(r, "UserBubbleBg",     "#2A3A5C");
        B(r, "UserBubbleFg",     "#CCD6F6");
        B(r, "UserBubbleBorder", "#00000000");
        B(r, "AsstBubbleBg",     "#131D30");
        B(r, "AsstBubbleFg",     "#CCD6F6");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",     "#080F1C");
        B(r, "ThinkPillBorder", "#1A2744");
        B(r, "ThinkText",       "#3D5880");
        B(r, "CursorColor",     "#7EB8F7");
        B(r, "SelectionColor",  "#4A7AB5");

        B(r, "ListHover",    "#111C30");
        B(r, "ListSelected", "#1A2744");

        B(r, "BtnBg",      "#1A2744");
        B(r, "BtnBgHover", "#253560");
        B(r, "BtnBorder",  "#2A3A5C");
        B(r, "BtnFg",      "#CCD6F6");

        B(r, "AccentBg",      "#2A5298");
        B(r, "AccentBgHover", "#3A6FCC");
        B(r, "AccentBorder",  "#3A6FCC");
    }

    // ── Banana ──────────────────────────────────────────────────────────────
    // Warm cream + olive green + golden yellow

    private static void ApplyBanana(IResourceDictionary r)
    {
        B(r, "AppBg",     "#FAFAF0");
        B(r, "ChromeBg",  "#3D5C0C");
        B(r, "SidebarBg", "#314A09");
        B(r, "PanelBg",   "#E8F0CC");
        B(r, "InputBg",   "#FFFFF0");

        B(r, "ChromeBorder", "#8AAA30");
        B(r, "CardBorder",   "#D4A800");

        B(r, "TextPrimary", "#1A1A00");
        B(r, "TextMuted",   "#F0F8D8");
        B(r, "TextFaint",   "#B0C870");
        B(r, "TextAccent",  "#E0B800");

        B(r, "UserBubbleBg",     "#E8C000");
        B(r, "UserBubbleFg",     "#1A1A00");
        B(r, "UserBubbleBorder", "#00000000");
        B(r, "AsstBubbleBg",     "#D4ECA0");
        B(r, "AsstBubbleFg",     "#1A2600");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",     "#EEF8D0");
        B(r, "ThinkPillBorder", "#96B040");
        B(r, "ThinkText",       "#5A7020");
        B(r, "CursorColor",     "#C8A000");
        B(r, "SelectionColor",  "#C8A000");

        B(r, "ListHover",    "#C8DC80");
        B(r, "ListSelected", "#B0CC50");

        B(r, "BtnBg",      "#4A7010");
        B(r, "BtnBgHover", "#3A5A08");
        B(r, "BtnBorder",  "#3A5A08");
        B(r, "BtnFg",      "#F0F8D8");

        B(r, "AccentBg",      "#C8A000");
        B(r, "AccentBgHover", "#E0B800");
        B(r, "AccentBorder",  "#A88000");
    }

    // ── Boujee ──────────────────────────────────────────────────────────────
    // Deep navy + rose gold / copper

    private static void ApplyBoujee(IResourceDictionary r)
    {
        B(r, "AppBg",     "#0C0D1E");
        B(r, "ChromeBg",  "#141628");
        B(r, "SidebarBg", "#0A0B18");
        B(r, "PanelBg",   "#1A1B2C");
        B(r, "InputBg",   "#141628");

        B(r, "ChromeBorder", "#C47A50");
        B(r, "CardBorder",   "#E08A60");

        B(r, "TextPrimary", "#F2D8C8");
        B(r, "TextMuted",   "#C09070");
        B(r, "TextFaint",   "#6A4A3A");
        B(r, "TextAccent",  "#D4865A");

        B(r, "UserBubbleBg",     "#B06040");
        B(r, "UserBubbleFg",     "#FCF0E8");
        B(r, "UserBubbleBorder", "#00000000");
        B(r, "AsstBubbleBg",     "#1A1B30");
        B(r, "AsstBubbleFg",     "#F2D8C8");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",     "#0C0D1C");
        B(r, "ThinkPillBorder", "#8A5040");
        B(r, "ThinkText",       "#9A6850");
        B(r, "CursorColor",     "#D4865A");
        B(r, "SelectionColor",  "#8A4030");

        B(r, "ListHover",    "#1A1B30");
        B(r, "ListSelected", "#242540");

        B(r, "BtnBg",      "#1A1B2C");
        B(r, "BtnBgHover", "#242540");
        B(r, "BtnBorder",  "#8A5040");
        B(r, "BtnFg",      "#F2D8C8");

        B(r, "AccentBg",      "#A85038");
        B(r, "AccentBgHover", "#C06048");
        B(r, "AccentBorder",  "#C06048");
    }

    // ── Cyberpunk ────────────────────────────────────────────────────────────
    // Near-black + neon cyan + neon magenta

    private static void ApplyCyberpunk(IResourceDictionary r)
    {
        B(r, "AppBg",     "#050508");
        B(r, "ChromeBg",  "#08090F");
        B(r, "SidebarBg", "#06070C");
        B(r, "PanelBg",   "#0A0B12");
        B(r, "InputBg",   "#070810");

        B(r, "ChromeBorder", "#00B8D8");
        B(r, "CardBorder",   "#FF00AA");

        B(r, "TextPrimary", "#C8F0FF");
        B(r, "TextMuted",   "#0090B0");
        B(r, "TextFaint",   "#005868");
        B(r, "TextAccent",  "#00D0F0");

        B(r, "UserBubbleBg",     "#CC0099");
        B(r, "UserBubbleFg",     "#F0F8FF");
        B(r, "UserBubbleBorder", "#00000000");
        B(r, "AsstBubbleBg",     "#001820");
        B(r, "AsstBubbleFg",     "#B0E8FF");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",     "#000C10");
        B(r, "ThinkPillBorder", "#007890");
        B(r, "ThinkText",       "#005868");
        B(r, "CursorColor",     "#00D0F0");
        B(r, "SelectionColor",  "#00A0C0");

        B(r, "ListHover",    "#001828");
        B(r, "ListSelected", "#002030");

        B(r, "BtnBg",      "#001520");
        B(r, "BtnBgHover", "#002030");
        B(r, "BtnBorder",  "#00B8D8");
        B(r, "BtnFg",      "#B0E8FF");

        B(r, "AccentBg",      "#BB0088");
        B(r, "AccentBgHover", "#DD00AA");
        B(r, "AccentBorder",  "#FF00CC");
    }

    // ── High Contrast ────────────────────────────────────────────────────────
    // Pure black + white + yellow — WCAG 2.1 AA throughout

    private static void ApplyHighContrast(IResourceDictionary r)
    {
        B(r, "AppBg",     "#000000");
        B(r, "ChromeBg",  "#0D0D0D");
        B(r, "SidebarBg", "#050505");
        B(r, "PanelBg",   "#111111");
        B(r, "InputBg",   "#0A0A0A");

        B(r, "ChromeBorder", "#FFFFFF");
        B(r, "CardBorder",   "#FFFF00");

        B(r, "TextPrimary", "#FFFFFF");
        B(r, "TextMuted",   "#DDDDDD");
        B(r, "TextFaint",   "#AAAAAA");
        B(r, "TextAccent",  "#FFFF00");

        B(r, "UserBubbleBg",     "#00336A");
        B(r, "UserBubbleFg",     "#FFFFFF");
        B(r, "UserBubbleBorder", "#00000000");
        B(r, "AsstBubbleBg",     "#111111");
        B(r, "AsstBubbleFg",     "#FFFFFF");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",     "#000000");
        B(r, "ThinkPillBorder", "#AAAAAA");
        B(r, "ThinkText",       "#CCCCCC");
        B(r, "CursorColor",     "#FFFF00");
        B(r, "SelectionColor",  "#002255");

        B(r, "ListHover",    "#1A1A1A");
        B(r, "ListSelected", "#002255");

        B(r, "BtnBg",      "#1A1A1A");
        B(r, "BtnBgHover", "#2A2A2A");
        B(r, "BtnBorder",  "#FFFFFF");
        B(r, "BtnFg",      "#FFFFFF");

        B(r, "AccentBg",      "#0044CC");
        B(r, "AccentBgHover", "#0055EE");
        B(r, "AccentBorder",  "#FFFF00");
    }

    // ── Hearth (default) ─────────────────────────────────────────────────────
    // Warm night: deep ink, candle amber, soft glass edges. Replies set in Fraunces.

    private static void ApplyHearth(IResourceDictionary r)
    {
        B(r, "AppBg",     "#0E0D16");
        B(r, "ChromeBg",  "#16141F");
        B(r, "SidebarBg", "#13111B");
        B(r, "PanelBg",   "#181621");
        B(r, "InputBg",   "#1D1A28");

        B(r, "ChromeBorder", "#2E2A36");
        B(r, "CardBorder",   "#FFC98A");

        B(r, "TextPrimary", "#EDE6DA");
        B(r, "TextMuted",   "#A79E92");   // 4.5:1+ on the ink background, even at small sizes
        B(r, "TextFaint",   "#6E665C");
        B(r, "TextAccent",  "#FFC98A");

        B(r, "UserBubbleBg",     "#1D1A28");
        B(r, "UserBubbleFg",     "#D9D0C2");
        B(r, "UserBubbleBorder", "#3A3442");
        B(r, "AsstBubbleBg",     "#00000000");   // replies read like a letter: no bubble
        B(r, "AsstBubbleFg",     "#EDE6DA");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",      "#15131D");
        B(r, "ThinkPillBorder",  "#3A3442");
        B(r, "ThinkText",        "#8C8378");
        B(r, "CursorColor",      "#FFC98A");
        B(r, "SelectionColor",   "#5A3A1A");

        B(r, "ListHover",    "#1F1C29");
        B(r, "ListSelected", "#2A2230");

        B(r, "BtnBg",      "#00000000");
        B(r, "BtnBgHover", "#221E2B");
        B(r, "BtnBorder",  "#3A3442");
        B(r, "BtnFg",      "#CFC6B8");

        B(r, "AccentBg",      "#FF9F45");
        B(r, "AccentBgHover", "#FFB466");
        B(r, "AccentBorder",  "#FFC98A");

        // Hearth layout tokens (other themes get derived values in ApplyLayoutTokens).
        B(r, "TextSecondary", "#CFC6B8");
        B(r, "AccentFg",      "#1A1420");
        B(r, "GlassBg",       "#F5181621");
        B(r, "GlassEdge",     "#33FFD6AA");
        B(r, "AccentSoftBg",  "#1AFF9F45");
    }

    // ── Layout tokens shared by every theme ──────────────────────────────────
    // The Hearth layout (presence orb, glass cards, rails) needs a few extra brushes.
    // Themes that don't define them get sensible values derived from their own palette.

    private static void ApplyLayoutTokens(IResourceDictionary r, string theme)
    {
        static Color C(IResourceDictionary d, string key, string fallback) =>
            d.TryGetValue(key, out var v) && v is ISolidColorBrush b ? b.Color : Color.Parse(fallback);
        static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        static Color Mix(Color a, Color b, double k) => Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * k), (byte)Math.Round(a.R + (b.R - a.R) * k),
            (byte)Math.Round(a.G + (b.G - a.G) * k), (byte)Math.Round(a.B + (b.B - a.B) * k));

        if (theme != "Hearth")
        {
            r["TextSecondary"] = new SolidColorBrush(C(r, "TextPrimary", "#CCCCCC"));
            r["AccentFg"]      = new SolidColorBrush(C(r, "UserBubbleFg", "#FFFFFF"));
            r["GlassBg"]       = new SolidColorBrush(WithAlpha(C(r, "PanelBg", "#202020"), 0xF2));
            r["GlassEdge"]     = new SolidColorBrush(C(r, "ChromeBorder", "#404040"));
            r["AccentSoftBg"]  = new SolidColorBrush(WithAlpha(C(r, "AccentBg", "#3A6FCC"), 0x1F));
        }

        // ── Window surface: Mica glows through a tint of the theme's background ──
        var appBg = C(r, "AppBg", "#101010");
        var text = C(r, "TextPrimary", "#EEEEEE");
        var muted = C(r, "TextMuted", "#999999");
        var glassEdge = C(r, "GlassEdge", "#40FFFFFF");
        bool light = theme == "Banana";
        byte tintAlpha = theme switch { "HighContrast" => 0xFF, "Banana" => 0xF2, _ => 0xD9 };
        r["WindowTint"] = new SolidColorBrush(WithAlpha(appBg, tintAlpha));
        r["SidebarGlass"] = new SolidColorBrush(WithAlpha(C(r, "SidebarBg", "#101010"), theme == "HighContrast" ? (byte)0xFF : (byte)0xB8));
        r["WindowEdge"] = new SolidColorBrush(WithAlpha(glassEdge, (byte)Math.Min(255, glassEdge.A * 0.8)));
        r["GlassEdgeStrong"] = new SolidColorBrush(WithAlpha(glassEdge, (byte)Math.Min(255, glassEdge.A * 1.9 + 24)));
        r["CaptionHoverBg"] = new SolidColorBrush(WithAlpha(text, light ? (byte)0x22 : (byte)0x16));
        r["AmbientStrength"] = theme switch
        {
            "HighContrast" => 0.0, "Banana" => 0.35, "Obsidian" => 0.7, "Dark" => 0.85, _ => 1.0,
        };

        // ── Fluent controls wear the theme: inputs, menus, tooltips, lists, scroll bars ──
        var input = C(r, "InputBg", "#202020");
        var glass = C(r, "GlassBg", "#F0202020");
        var hover = C(r, "ListHover", "#202020");
        var selected = C(r, "AccentSoftBg", "#20FFFFFF");
        var textAccent = C(r, "TextAccent", "#FFFFFF");
        var accentEdge = C(r, "AccentBorder", "#FFFFFF");
        void Set(Color c, params string[] keys) { foreach (var k in keys) r[k] = new SolidColorBrush(c); }

        Set(input, "TextControlBackground", "TextControlBackgroundFocused", "ComboBoxBackground",
            "ComboBoxBackgroundUnfocused", "ComboBoxBackgroundFocused");
        Set(Mix(input, text, light ? 0.04 : 0.035), "TextControlBackgroundPointerOver", "ComboBoxBackgroundPointerOver",
            "ComboBoxBackgroundPressed");
        Set(glassEdge, "TextControlBorderBrush", "ComboBoxBorderBrush", "ComboBoxBackgroundBorderBrushUnfocused");
        Set(WithAlpha(glassEdge, (byte)Math.Min(255, glassEdge.A * 1.9 + 24)), "TextControlBorderBrushPointerOver", "ComboBoxBorderBrushPointerOver",
            "ComboBoxBorderBrushPressed");
        Set(accentEdge, "TextControlBorderBrushFocused", "ComboBoxBackgroundBorderBrushFocused");
        Set(text, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
            "ComboBoxForeground", "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed",
            "ToolTipForeground", "MenuFlyoutItemForeground", "ComboBoxItemForeground", "ComboBoxItemForegroundPointerOver",
            "ComboBoxItemForegroundPressed", "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed",
            "TabItemHeaderForegroundSelected", "TabItemHeaderForegroundSelectedPointerOver", "ExpanderHeaderForeground");
        Set(muted, "TextControlPlaceholderForeground", "ComboBoxPlaceHolderForeground", "ComboBoxDropDownGlyphForeground",
            "MenuFlyoutItemKeyboardAcceleratorTextForeground", "MenuFlyoutSubItemChevron", "ScrollBarButtonArrowForeground",
            "TabItemHeaderForegroundUnselected", "ExpanderChevronForeground");
        Set(textAccent, "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed", "ComboBoxItemForegroundSelected",
            "ComboBoxItemForegroundSelectedPointerOver", "TabItemHeaderForegroundUnselectedPointerOver",
            "MenuFlyoutSubItemChevronPointerOver", "MenuFlyoutSubItemChevronSubMenuOpened");
        Set(glass, "ToolTipBackground", "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground", "ComboBoxDropDownBackground");
        Set(glassEdge, "ToolTipBorderBrush", "MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush", "ComboBoxDropDownBorderBrush");
        Set(Colors.Transparent, "MenuFlyoutItemBackground", "ComboBoxItemBackground", "ScrollBarTrackFill", "ScrollBarBackground",
            "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush");
        Set(hover, "MenuFlyoutItemBackgroundPointerOver", "ComboBoxItemBackgroundPointerOver", "SystemControlHighlightListLowBrush",
            "ExpanderHeaderBackgroundPointerOver");
        Set(selected, "MenuFlyoutItemBackgroundPressed", "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundSelectedPointerOver",
            "ComboBoxItemBackgroundPressed", "SystemControlHighlightListAccentLowBrush");
        Set(Mix(selected, text, 0.06), "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightListAccentHighBrush",
            "SystemControlHighlightListMediumBrush");
        Set(WithAlpha(muted, 0x88), "ScrollBarThumbBackgroundColor", "ScrollBarPanningThumbBackground");
        Set(WithAlpha(text, 0xAA), "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed");
        Set(WithAlpha(text, 0x0C), "ScrollBarTrackFillPointerOver");
        Set(C(r, "BtnBg", "#202020"), "ButtonBackground", "ExpanderHeaderBackground", "ExpanderContentBackground");
        Set(C(r, "BtnBgHover", "#303030"), "ButtonBackgroundPointerOver", "ButtonBackgroundPressed");
        Set(glassEdge, "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed");
        // Disabled plain buttons (e.g. the quiet "edit" / "try again" links) stay transparent, just faded.
        Set(Colors.Transparent, "ButtonBackgroundDisabled", "ButtonBorderBrushDisabled");
        Set(WithAlpha(muted, 0x80), "ButtonForegroundDisabled");
        Set(C(r, "AccentBg", "#3A6FCC"), "AccentButtonBackground", "TabItemHeaderSelectedPipeFill");
        Set(C(r, "AccentBgHover", "#3A6FCC"), "AccentButtonBackgroundPointerOver", "AccentButtonBackgroundPressed");
        r["OverlayCornerRadius"] = new CornerRadius(12);
        r["ControlCornerRadius"] = new CornerRadius(10);

        // Fluent's own controls (sliders, toggles, check boxes, progress) default to Windows blue;
        // point their accent resources at the theme's accent so every window matches.
        var accent = C(r, "AccentBg", "#3A6FCC");
        var accentHover = C(r, "AccentBgHover", accent.ToString());
        // Fluent's "system accent" otherwise follows the Windows accent colour (green, blue...) and
        // leaks into tree selections and a few other controls; point it at the theme's accent too.
        r["SystemAccentColor"] = accent;
        r["SystemAccentColorLight1"] = Mix(accent, Colors.White, 0.18);
        r["SystemAccentColorLight2"] = Mix(accent, Colors.White, 0.34);
        r["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.5);
        r["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.18);
        r["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.34);
        r["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.5);
        foreach (var key in new[] { "TreeViewItemBackground", "TreeViewItemBorderBrush", "TreeViewItemBorderBrushPointerOver",
                                    "TreeViewItemBorderBrushSelected", "TreeViewItemBorderBrushSelectedPointerOver",
                                    "TreeViewItemBorderBrushPressed", "TreeViewItemBorderBrushSelectedPressed" })
            r[key] = new SolidColorBrush(Colors.Transparent);
        foreach (var key in new[] { "TreeViewItemBackgroundPointerOver", "TreeViewItemBackgroundPressed" })
            r[key] = new SolidColorBrush(C(r, "ListHover", "#202020"));
        foreach (var key in new[] { "TreeViewItemBackgroundSelected", "TreeViewItemBackgroundSelectedPointerOver", "TreeViewItemBackgroundSelectedPressed" })
            r[key] = new SolidColorBrush(C(r, "AccentSoftBg", "#20FFFFFF"));
        foreach (var key in new[] { "TreeViewItemForeground", "TreeViewItemForegroundPointerOver", "TreeViewItemForegroundPressed" })
            r[key] = new SolidColorBrush(C(r, "TextPrimary", "#EEEEEE"));
        foreach (var key in new[] { "TreeViewItemForegroundSelected", "TreeViewItemForegroundSelectedPointerOver", "TreeViewItemForegroundSelectedPressed" })
            r[key] = new SolidColorBrush(C(r, "TextAccent", "#FFFFFF"));
        var onAccent = C(r, "AccentFg", "#FFFFFF");
        foreach (var key in new[] { "SliderThumbBackground", "SliderTrackValueFill", "ToggleSwitchFillOn",
                                    "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
                                    "RadioButtonOuterEllipseCheckedStroke", "RadioButtonOuterEllipseCheckedFill",
                                    "ProgressBarForeground", "SystemControlHighlightAccentBrush" })
            r[key] = new SolidColorBrush(accent);
        foreach (var key in new[] { "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
                                    "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                                    "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed",
                                    "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed",
                                    "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPressed",
                                    "RadioButtonOuterEllipseCheckedStrokePointerOver", "RadioButtonOuterEllipseCheckedFillPointerOver" })
            r[key] = new SolidColorBrush(accentHover);
        foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed" })
            r[key] = new SolidColorBrush(onAccent);
        foreach (var key in new[] { "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
                                    "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver",
                                    "CheckBoxCheckGlyphForegroundCheckedPressed" })
            r[key] = new SolidColorBrush(onAccent);

        // Presence orb colours for the app's default personality, per theme.
        var (core, edge, deep) = theme switch
        {
            "Obsidian"     => ("#F2D27A", "#C4960E", "#3A2808"),
            "Banana"       => ("#FFF6C2", "#E8C21C", "#6B5A08"),
            "Boujee"       => ("#FFD9E8", "#E0679A", "#5A1636"),
            "Cyberpunk"    => ("#C9FFFB", "#00E5D0", "#3A0A5A"),
            "Opulent"      => ("#F3E3A6", "#D4A818", "#200A3C"),
            "HighContrast" => ("#FFFFFF", "#FFE600", "#000000"),
            "Dark"         => ("#B9D6FF", "#3A6FCC", "#0D1526"),
            _              => ("#FFE2B5", "#FF9F45", "#8A3D12"),   // Hearth amber
        };
        r["OrbCore"] = Color.Parse(core);
        r["OrbEdge"] = Color.Parse(edge);
        r["OrbDeep"] = Color.Parse(deep);

        // Replies: Hearth reads like a letter (Fraunces, light, a touch larger); other themes
        // keep their familiar interface font. Emoji/symbol fonts stay as fallbacks.
        bool letter = theme == "Hearth";
        r["ReplyFont"] = letter
            ? new FontFamily("avares://TalkBuddy/Assets/Fonts#Fraunces 9pt, Segoe UI Emoji, Segoe UI Symbol")
            : new FontFamily("Segoe UI Emoji, Segoe UI, Segoe UI Symbol");
        r["ReplyWeight"] = letter ? FontWeight.Light : FontWeight.Normal;
        _replyScale = letter ? 1.22 : 1.0;
        r["ReplyFontSize"] = Math.Round(_chatFontPx * _replyScale);
    }

    // ── Obsidian ─────────────────────────────────────────────────────────────
    // Matte graphite-black + dark antique gold + glass-edge bubble borders

    private static void ApplyObsidian(IResourceDictionary r)
    {
        B(r, "AppBg",     "#111110");
        B(r, "ChromeBg",  "#1C1B19");
        B(r, "SidebarBg", "#0D0D0C");
        B(r, "PanelBg",   "#1E1D1A");
        B(r, "InputBg",   "#242320");

        B(r, "ChromeBorder", "#7A5E0A");
        B(r, "CardBorder",   "#C4960E");

        B(r, "TextPrimary", "#E8E2D4");
        B(r, "TextMuted",   "#8A7850");
        B(r, "TextFaint",   "#3A3220");
        B(r, "TextAccent",  "#CCA010");

        B(r, "UserBubbleBg",     "#3A2808");
        B(r, "UserBubbleFg",     "#F2E8D0");
        B(r, "UserBubbleBorder", "#B08010");
        B(r, "AsstBubbleBg",     "#1C1B18");
        B(r, "AsstBubbleFg",     "#E8E2D4");
        B(r, "AsstBubbleBorder", "#3C3830");
        B(r, "ThinkPillBg",      "#141210");
        B(r, "ThinkPillBorder",  "#504020");
        B(r, "ThinkText",        "#6A5A30");
        B(r, "CursorColor",      "#CCA010");
        B(r, "SelectionColor",   "#5A4208");

        B(r, "ListHover",    "#262420");
        B(r, "ListSelected", "#302C1C");

        B(r, "BtnBg",      "#252320");
        B(r, "BtnBgHover", "#302D28");
        B(r, "BtnBorder",  "#6A5208");
        B(r, "BtnFg",      "#E8E2D4");

        B(r, "AccentBg",      "#8C6A06");
        B(r, "AccentBgHover", "#A87E0A");
        B(r, "AccentBorder",  "#C4960E");
    }

    // ── Opulent ──────────────────────────────────────────────────────────────
    // Deep purple + gold

    private static void ApplyOpulent(IResourceDictionary r)
    {
        B(r, "AppBg",     "#180830");
        B(r, "ChromeBg",  "#200A3C");
        B(r, "SidebarBg", "#130626");
        B(r, "PanelBg",   "#200A3C");
        B(r, "InputBg",   "#1A0A32");

        B(r, "ChromeBorder", "#C0900A");
        B(r, "CardBorder",   "#E0B020");

        B(r, "TextPrimary", "#F0E4D0");
        B(r, "TextMuted",   "#C09A30");
        B(r, "TextFaint",   "#6A5010");
        B(r, "TextAccent",  "#D4A818");

        B(r, "UserBubbleBg",     "#A87E08");
        B(r, "UserBubbleFg",     "#FFF8E8");
        B(r, "UserBubbleBorder", "#00000000");
        B(r, "AsstBubbleBg",     "#250C48");
        B(r, "AsstBubbleFg",     "#F0E4D0");
        B(r, "AsstBubbleBorder", "#00000000");
        B(r, "ThinkPillBg",     "#10061E");
        B(r, "ThinkPillBorder", "#7A5808");
        B(r, "ThinkText",       "#8A6A18");
        B(r, "CursorColor",     "#D4A818");
        B(r, "SelectionColor",  "#7A5808");

        B(r, "ListHover",    "#280C4C");
        B(r, "ListSelected", "#321260");

        B(r, "BtnBg",      "#260A44");
        B(r, "BtnBgHover", "#321260");
        B(r, "BtnBorder",  "#7A5808");
        B(r, "BtnFg",      "#F0E4D0");

        B(r, "AccentBg",      "#9A7208");
        B(r, "AccentBgHover", "#B88A10");
        B(r, "AccentBorder",  "#B88A10");
    }
}

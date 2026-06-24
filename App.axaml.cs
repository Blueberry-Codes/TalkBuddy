using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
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

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    public static void ApplyFontSize(int px)
    {
        if (Current is null) return;
        Current.Resources["ChatFontSize"] = (double)px;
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
            _              => ApplyDark,
        };
        apply(Current.Resources);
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

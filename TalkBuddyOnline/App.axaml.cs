using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using TalkBuddyOnline.Models;
using TalkBuddyOnline.Views;

namespace TalkBuddyOnline;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var settings = SharedSettings.Load();
        ApplyTheme(settings.ThemeName);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            // llama-server was started by this app, so stop it when the app exits
            desktop.Exit += (_, _) => LlamaCppSetupWindow.StopServerOnExit();
        }

        base.OnFrameworkInitializationCompleted();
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
            _              => ApplyHearth,   // TalkBuddy's default theme; also covers unknown names
        };
        apply(Current.Resources);
        // Text on accent buttons: dark ink on Hearth's amber, the usual button text elsewhere.
        Current.Resources["AccentFg"] = apply == ApplyHearth
            ? new SolidColorBrush(Color.Parse("#1A1420"))
            : Current.Resources.TryGetValue("BtnFg", out var fg) && fg is IBrush brush ? brush : Brushes.White;
    }

    private static void B(IResourceDictionary r, string key, string hex)
        => r[key] = new SolidColorBrush(Color.Parse(hex));

    // Warm "Hearth" palette, matching TalkBuddy's default theme.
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
        B(r, "TextMuted",   "#A79E92");
        B(r, "TextFaint",   "#6E665C");
        B(r, "TextAccent",  "#FFC98A");
        B(r, "BtnBg",      "#1D1A28");
        B(r, "BtnBgHover", "#26222F");
        B(r, "BtnBorder",  "#3A3442");
        B(r, "BtnFg",      "#CFC6B8");
        B(r, "AccentBg",      "#FF9F45");
        B(r, "AccentBgHover", "#FFB466");
        B(r, "AccentBorder",  "#FFC98A");
        B(r, "StatusWait", "#FFB466");
        B(r, "StatusOk",   "#7BC47F");
        B(r, "StatusBad",  "#F07A6A");
    }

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
        B(r, "BtnBg",      "#1A2744");
        B(r, "BtnBgHover", "#253560");
        B(r, "BtnBorder",  "#2A3A5C");
        B(r, "BtnFg",      "#CCD6F6");
        B(r, "AccentBg",      "#2A5298");
        B(r, "AccentBgHover", "#3A6FCC");
        B(r, "AccentBorder",  "#3A6FCC");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }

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
        B(r, "BtnBg",      "#4A7010");
        B(r, "BtnBgHover", "#3A5A08");
        B(r, "BtnBorder",  "#3A5A08");
        B(r, "BtnFg",      "#F0F8D8");
        B(r, "AccentBg",      "#C8A000");
        B(r, "AccentBgHover", "#E0B800");
        B(r, "AccentBorder",  "#A88000");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }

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
        B(r, "BtnBg",      "#1A1B2C");
        B(r, "BtnBgHover", "#242540");
        B(r, "BtnBorder",  "#8A5040");
        B(r, "BtnFg",      "#F2D8C8");
        B(r, "AccentBg",      "#A85038");
        B(r, "AccentBgHover", "#C06048");
        B(r, "AccentBorder",  "#C06048");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }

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
        B(r, "BtnBg",      "#001520");
        B(r, "BtnBgHover", "#002030");
        B(r, "BtnBorder",  "#00B8D8");
        B(r, "BtnFg",      "#B0E8FF");
        B(r, "AccentBg",      "#BB0088");
        B(r, "AccentBgHover", "#DD00AA");
        B(r, "AccentBorder",  "#FF00CC");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }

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
        B(r, "BtnBg",      "#1A1A1A");
        B(r, "BtnBgHover", "#2A2A2A");
        B(r, "BtnBorder",  "#FFFFFF");
        B(r, "BtnFg",      "#FFFFFF");
        B(r, "AccentBg",      "#0044CC");
        B(r, "AccentBgHover", "#0055EE");
        B(r, "AccentBorder",  "#FFFF00");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }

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
        B(r, "BtnBg",      "#260A44");
        B(r, "BtnBgHover", "#321260");
        B(r, "BtnBorder",  "#7A5808");
        B(r, "BtnFg",      "#F0E4D0");
        B(r, "AccentBg",      "#9A7208");
        B(r, "AccentBgHover", "#B88A10");
        B(r, "AccentBorder",  "#B88A10");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }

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
        B(r, "BtnBg",      "#252320");
        B(r, "BtnBgHover", "#302D28");
        B(r, "BtnBorder",  "#6A5208");
        B(r, "BtnFg",      "#E8E2D4");
        B(r, "AccentBg",      "#8C6A06");
        B(r, "AccentBgHover", "#A87E0A");
        B(r, "AccentBorder",  "#C4960E");
        B(r, "StatusWait", "#FF9800");
        B(r, "StatusOk",   "#4CAF50");
        B(r, "StatusBad",  "#F44336");
    }
}

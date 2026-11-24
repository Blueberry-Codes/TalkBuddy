using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Helpers;

namespace TalkBuddy.Views;

public enum WelcomeAction { StartChat, CheckSetup }

public partial class WelcomeWindow : Window
{
    public WelcomeWindow()
    {
        InitializeComponent();
        WelcomeOrb.Animate = Motion.Enabled;
        // The first impression: the orb kindles, then the welcome settles in under it.
        Opened += (_, _) =>
        {
            _ = Motion.Kindle(WelcomeOrb);
            _ = Motion.Rise(WelcomeBody.Children[1], 10, 520, 260);
            _ = Motion.Rise(WelcomeBody.Children[2], 10, 520, 360);
            _ = Motion.Rise(WelcomeBody.Children[3], 12, 560, 480);
        };
    }

    private void StartChatBtn_Click(object? sender, RoutedEventArgs e)
        => Close(WelcomeAction.StartChat);

    private void SetupBtn_Click(object? sender, RoutedEventArgs e)
        => Close(WelcomeAction.CheckSetup);
}

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

public enum WelcomeAction { StartChat, CheckSetup }

public partial class WelcomeWindow : Window
{
    public WelcomeWindow() => InitializeComponent();

    private void StartChatBtn_Click(object? sender, RoutedEventArgs e)
        => Close(WelcomeAction.StartChat);

    private void SetupBtn_Click(object? sender, RoutedEventArgs e)
        => Close(WelcomeAction.CheckSetup);
}

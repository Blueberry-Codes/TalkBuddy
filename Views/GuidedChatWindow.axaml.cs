using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

public partial class GuidedChatWindow : Window
{
    private readonly Func<string, bool>? _usePrompt;
    public GuidedChatWindow() : this(null) { }
    public GuidedChatWindow(Func<string, bool>? usePrompt)
    {
        _usePrompt = usePrompt;
        InitializeComponent();
    }

    private void WritingBtn_Click(object? sender, RoutedEventArgs e) =>
        PromptText.Text = "Help me write a short, friendly thank-you message to someone who helped me. Ask me what they did before drafting it.";
    private void ExplainBtn_Click(object? sender, RoutedEventArgs e) =>
        PromptText.Text = "Explain how a rainbow forms in plain English, with one simple example.";
    private void StoryBtn_Click(object? sender, RoutedEventArgs e) =>
        PromptText.Text = "Let's make a short story together. First, ask me where it takes place and what kind of main character I would like.";
    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close();
    private void UseBtn_Click(object? sender, RoutedEventArgs e)
    {
        var prompt = PromptText.Text?.Trim() ?? "";
        if (prompt.Length == 0) { FeedbackLabel.Text = "Choose a starting point or write a message first."; return; }
        if (_usePrompt?.Invoke(prompt) == true) Close();
        else FeedbackLabel.Text = "Your existing draft or reply needs attention first. Finish the reply or keep, send, or clear your current draft before using a starter.";
    }
}

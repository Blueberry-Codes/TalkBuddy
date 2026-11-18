using Avalonia.Threading;

namespace TalkBuddy.Views;

public partial class MainWindow
{
    private bool TryUseStarterPrompt(string prompt)
    {
        if (!_isIdle || Documents.IsBusy || !string.IsNullOrWhiteSpace(InputBox.Text)) return false;
        InputBox.Text = prompt;
        SetStatus(_modelLoaded ? "Starter added. Edit it if you like, then press Send."
            : "Starter added. Choose a model, then press Send when you're ready.");
        Dispatcher.UIThread.Post(() => { Activate(); InputBox.Focus(); });
        return true;
    }
}

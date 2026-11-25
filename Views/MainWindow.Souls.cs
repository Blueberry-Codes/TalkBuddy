using Avalonia.Interactivity;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// The Souls window and the quick soul picker. Both the old Soul Manager and Soul Forge entry points
/// open the one Souls window (Forge starts on a freshly rolled soul). Its "Say hello" borrows the
/// loaded chat model for one short reply, reserved through <see cref="ModelIsFree"/> like a chat turn.
/// </summary>
public partial class MainWindow
{
    private bool _soulSampleActive;
    private bool _soulsOpen;

    private static string SoulsDir => Path.Combine(AppContext.BaseDirectory, "Souls");

    private async void SoulPickerBtn_Click(object? sender, RoutedEventArgs e)
    {
        PresencePopup.IsOpen = false;
        CommandPopup.IsOpen = false;
        var dlg = new SoulPickerWindow(_souls.Souls, _settings.FavoriteSouls, _souls.Active?.Name, _saveSettings);
        var selected = await dlg.ShowDialog<SoulPreset?>(this);
        if (selected is not null) ApplySoul(selected);
        else if (dlg.OpenLibraryRequested) await OpenSoulsAsync(startNew: false);
    }

    private async void SoulManagerBtn_Click(object? sender, RoutedEventArgs e) => await OpenSoulsAsync(startNew: false);

    private async void SoulForgeBtn_Click(object? sender, RoutedEventArgs e) => await OpenSoulsAsync(startNew: true);

    private async Task OpenSoulsAsync(bool startNew)
    {
        if (_soulsOpen) return;
        _soulsOpen = true;
        MorePopup.IsOpen = false;
        try
        {
            var dlg = new SoulsWindow(SoulsDir, _settings.FavoriteSouls, _settings.LockedSouls, _saveSettings, OnSoulRenamed,
                                      activeName: _souls.Active?.Name, startNew: startNew,
                                      animate: _settings.GentleAnimations, sayHello: SoulSayHelloAsync,
                                      defaultVoice: _settings.VoiceName);
            var selected = await dlg.ShowDialog<SoulPreset?>(this);
            LoadSouls();   // re-resolves the active soul via LastSoulName, which OnSoulRenamed keeps current
            RefreshRail(); // a soul may have a new glow
            if (selected is not null) ApplySoul(_souls.FindByName(selected.Name) ?? selected);
            else UpdateStatus();
        }
        finally { _soulsOpen = false; }
    }

    /// <summary>One short "who are you?" reply as the given soul, for the Souls window's taste card.</summary>
    private async Task<string> SoulSayHelloAsync(string systemPrompt, Action<string> onToken, CancellationToken ct)
    {
        if (!_modelLoaded) throw new InvalidOperationException("Load a model in TalkBuddy first, then they can say hello.");
        if (!CanStartTurn) throw new InvalidOperationException("TalkBuddy is busy with something else right now. Try again once it has finished.");

        var backend = _backend;
        string? final = null, error = null;
        void Token(string t) => onToken(t);
        void Done(string text) => final = text;
        void Failed(string message) => error = message;

        _soulSampleActive = true;
        UpdateChatAvailability();
        backend.OnToken += Token;
        backend.OnComplete += Done;
        backend.OnError += Failed;
        try
        {
            var history = new List<ConversationMessage>
            {
                new(MessageRole.System, systemPrompt),
                new(MessageRole.User, SoulsWindow.HelloQuestion + " Please say hello and introduce yourself in two or three sentences."),
            };
            await Task.Run(() => backend.SendAsync(history, ct), CancellationToken.None);
        }
        finally
        {
            backend.OnToken -= Token;
            backend.OnComplete -= Done;
            backend.OnError -= Failed;
            _soulSampleActive = false;
            UpdateChatAvailability();
        }

        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(final) && error is not null)
            throw new InvalidOperationException($"The model couldn't answer: {error}");
        return final ?? "";
    }
}

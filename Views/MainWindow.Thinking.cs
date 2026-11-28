using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// The composer's "think" chip. Thinking models write private notes before they answer, which helps with tricky
/// questions (maths, logic, plans) and only costs time for quick ones, so the person chooses per message. The chip shows
/// only when it would do something: the model thinks (its chat template has a thinking switch, or a reply came with
/// thinking) and the chat engine can ask it not to (the built-in engine, Ollama, a llama.cpp server; not the classic engine).
/// </summary>
public partial class MainWindow
{
    private string? _seenThinkingFrom;   // the model whose reply came with thinking this session (Ollama has no file to read)

    /// <summary>True when the "think" chip applies to the loaded model.</summary>
    private bool ModelCanThink
    {
        get
        {
            if (!_modelLoaded || _backend is not { CanSkipThinking: true } || _models.Active?.Id is not { Length: > 0 } id) return false;
            if (id == _seenThinkingFrom) return true;
            try { return File.Exists(id) && GgufReader.Read(id)?.ThinkingSwitch == true; }
            catch { return false; }
        }
    }

    /// <summary>Whether a chat turn thinks first: always, unless the chip shows and is switched off.</summary>
    private bool ThinkThisTurn => _settings.ChatThinking || !ModelCanThink;

    private void RefreshThinkChip()
    {
        ThinkBtn.IsVisible = ModelCanThink;
        ThinkBtn.Classes.Set("on", _settings.ChatThinking);
        ToolTip.SetTip(ThinkBtn, _settings.ChatThinking
            ? "Thinks before answering: better for tricky questions, but slower. Click to have it answer right away."
            : "Answers right away. Click to have it think first, which is better for tricky questions but slower.");
    }

    private void ThinkBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ChatThinking = !_settings.ChatThinking;
        _saveSettings();
        RefreshThinkChip();
    }

    /// <summary>A reply came with thinking: this model thinks, so the chip shows for it from now on.</summary>
    private void NoteModelThinks()
    {
        if (_models.Active?.Id is not { Length: > 0 } id || id == _seenThinkingFrom) return;
        _seenThinkingFrom = id;
        RefreshThinkChip();
    }
}

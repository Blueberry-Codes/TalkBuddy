using System.ComponentModel;

namespace TalkBuddy.ViewModels;

public class ConversationItemVM : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public string Id        { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string SoulName  { get; set; } = "";

    /// <summary>The soul's glow colour, used for the journal dot (Hearth design).</summary>
    public Avalonia.Media.IBrush SoulBrush => TalkBuddy.Services.SoulColors.For(SoulName).EdgeBrush;

    public string ModelSoulLabel =>
        string.Join(" · ", new[] { SoulName, ModelName }.Where(s => !string.IsNullOrEmpty(s)));
    public bool HasModelSoul => !string.IsNullOrEmpty(ModelSoulLabel);

    private string _title = "";
    public string Title
    {
        get => _title;
        set { _title = value; Notify(nameof(Title)); }
    }

    private string _dateLabel = "";
    public string DateLabel
    {
        get => _dateLabel;
        set { _dateLabel = value; Notify(nameof(DateLabel)); }
    }
}

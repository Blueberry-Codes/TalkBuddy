using Avalonia;
using Avalonia.Media;

namespace TalkBuddy.ViewModels;

/// <summary>
/// One glowing dot in the slim journal rail (Hearth design): a recent conversation, coloured by
/// the soul it was with. The current conversation's dot is larger with a soft ring; a gap
/// separates days. Hovering shows <see cref="Title"/> and <see cref="Meta"/> in a tooltip.
/// </summary>
public sealed record RailDotVM(ConversationItemVM Item, string Title, string Meta, IBrush Brush,
    double Size, double Ring, Thickness Margin);

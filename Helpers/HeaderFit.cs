using Avalonia;
using Avalonia.Controls;

namespace TalkBuddy.Helpers;

/// <summary>
/// Fits a header chip ("Painting with ...", "Filming with ...") into the room its column leaves. The Lightbox and
/// Video Studio headers centre their title, so the right side gets a fixed share of the width; a long model name
/// used to run past it, under the window's own buttons (or be cut off at the edge). When room is short the label
/// goes first, then the name is shortened with "..." (its tooltip still has all of it).
/// </summary>
internal static class HeaderFit
{
    /// <param name="header">The header grid.</param>
    /// <param name="column">The chip's column (a star column, so its width doesn't depend on what's in it).</param>
    /// <param name="beside">Other buttons in the same column, before the chip (8 px apart).</param>
    /// <param name="label">The muted "Painting with" words.</param>
    /// <param name="name">The model's name, which shortens.</param>
    public static void Attach(Grid header, int column, Control[] beside, TextBlock label, TextBlock name)
    {
        const double chrome = 24 + 22 + 16 + 12 + 4;   // padding, colour swatch, two gaps, chevron, border
        const double nameAtLeast = 110;
        double labelWidth = 0;   // remembered from when the label was last shown (a hidden one measures 0)
        void Fit()
        {
            if (header.ColumnDefinitions.Count <= column) return;
            double width = header.ColumnDefinitions[column].ActualWidth;
            if (label.IsVisible && label.DesiredSize.Width > 0) labelWidth = label.DesiredSize.Width + 8;
            if (width <= 0 || labelWidth == 0) return;   // not laid out yet
            double room = width - beside.Sum(b => b.IsVisible ? b.Bounds.Width + 8 : 0) - chrome;
            bool showLabel = room - labelWidth >= nameAtLeast;
            double max = Math.Round(Math.Clamp(room - (showLabel ? labelWidth : 0), 40, 170));
            // Only real changes: setting the same values again would start another layout pass
            if (label.IsVisible != showLabel) label.IsVisible = showLabel;
            if (Math.Abs(name.MaxWidth - max) >= 1) name.MaxWidth = max;
        }
        // After every layout pass: the column's share changes when the title, the tabs or the window do, and the
        // header's own size doesn't always change with it (the tabs get their width after the fonts load)
        header.LayoutUpdated += (_, _) => Fit();
    }
}

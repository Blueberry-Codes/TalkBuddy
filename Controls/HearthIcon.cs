using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace TalkBuddy.Controls;

/// <summary>
/// A line icon drawn from a 24×24 path (the same geometry style as the Hearth mockups).
/// It strokes with the inherited foreground colour, so an icon inside a button follows the
/// button's normal/hover/accent colours automatically. No emoji, no bitmaps.
/// </summary>
public sealed class HearthIcon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<HearthIcon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<HearthIcon, double>(nameof(Size), 18);
    public static readonly StyledProperty<double> StrokeWidthProperty =
        AvaloniaProperty.Register<HearthIcon, double>(nameof(StrokeWidth), 1.7);

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public double StrokeWidth { get => GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }

    static HearthIcon()
    {
        AffectsRender<HearthIcon>(DataProperty, StrokeWidthProperty, TextElement.ForegroundProperty);
        AffectsMeasure<HearthIcon>(SizeProperty);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (Data is null || Size <= 0) return;
        var brush = GetValue(TextElement.ForegroundProperty) ?? Brushes.White;
        double k = Size / 24.0;
        var pen = new Pen(brush, StrokeWidth / k, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(k, k)))
            context.DrawGeometry(null, pen, Data);
    }
}

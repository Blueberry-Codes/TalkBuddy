using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace TalkBuddy.Controls;

/// <summary>What the presence is doing right now.</summary>
public enum OrbMood { Idle, Thinking, Speaking }

/// <summary>
/// The "presence" of the current soul (Hearth design): a softly glowing orb that slowly
/// breathes while idle, and pulses with expanding rings while thinking or speaking.
/// Drawn directly (radial gradients, no bitmaps) on a light timer, so it stays crisp at any
/// size and can be switched to a still image when <see cref="Animate"/> is off
/// (the "Gentle animations" setting, for people sensitive to motion).
/// The orb fills the control's bounds; its glow spills softly outside them.
/// </summary>
public sealed class PresenceOrb : Control
{
    public static readonly StyledProperty<Color> CoreProperty =
        AvaloniaProperty.Register<PresenceOrb, Color>(nameof(Core), Color.Parse("#FFE2B5"));
    public static readonly StyledProperty<Color> EdgeProperty =
        AvaloniaProperty.Register<PresenceOrb, Color>(nameof(Edge), Color.Parse("#FF9F45"));
    public static readonly StyledProperty<Color> DeepProperty =
        AvaloniaProperty.Register<PresenceOrb, Color>(nameof(Deep), Color.Parse("#8A3D12"));
    public static readonly StyledProperty<OrbMood> MoodProperty =
        AvaloniaProperty.Register<PresenceOrb, OrbMood>(nameof(Mood), OrbMood.Idle);
    public static readonly StyledProperty<bool> AnimateProperty =
        AvaloniaProperty.Register<PresenceOrb, bool>(nameof(Animate), true);
    /// <summary>How far the glow reaches, as a multiple of the orb's radius (0 = no glow).</summary>
    public static readonly StyledProperty<double> GlowReachProperty =
        AvaloniaProperty.Register<PresenceOrb, double>(nameof(GlowReach), 1.9);

    public Color Core { get => GetValue(CoreProperty); set => SetValue(CoreProperty, value); }
    public Color Edge { get => GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public Color Deep { get => GetValue(DeepProperty); set => SetValue(DeepProperty, value); }
    public OrbMood Mood { get => GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    public bool Animate { get => GetValue(AnimateProperty); set => SetValue(AnimateProperty, value); }
    public double GlowReach { get => GetValue(GlowReachProperty); set => SetValue(GlowReachProperty, value); }

    static PresenceOrb()
    {
        AffectsRender<PresenceOrb>(CoreProperty, EdgeProperty, DeepProperty, MoodProperty, GlowReachProperty);
    }

    private DispatcherTimer? _timer;
    private readonly DateTime _start = DateTime.UtcNow;
    // Colours actually drawn: they ease toward Core/Edge/Deep so a soul switch glows across.
    private Color _dCore, _dEdge, _dDeep;
    private bool _colorsPrimed;
    private DateTime _lastFrame = DateTime.UtcNow;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTimer();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AnimateProperty || change.Property == IsVisibleProperty) UpdateTimer();
    }

    private void UpdateTimer()
    {
        bool want = Animate && IsVisible && this.IsAttachedToVisualTree();
        if (want && _timer is null)
        {
            // ~30 fps is plenty for a slow glow and keeps CPU use negligible.
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => InvalidateVisual());
            _timer.Start();
        }
        else if (!want) StopTimer();
        InvalidateVisual();
    }

    private void StopTimer()
    {
        _timer?.Stop();
        _timer = null;
    }

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    private static Color Lerp(Color a, Color b, double k) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * k), (byte)Math.Round(a.R + (b.R - a.R) * k),
        (byte)Math.Round(a.G + (b.G - a.G) * k), (byte)Math.Round(a.B + (b.B - a.B) * k));

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width; var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var center = new Point(w / 2, h / 2);
        double baseR = Math.Min(w, h) / 2;

        double t = Animate ? (DateTime.UtcNow - _start).TotalSeconds : 0;
        var now = DateTime.UtcNow;
        if (!_colorsPrimed || !Animate)
        {
            _dCore = Core; _dEdge = Edge; _dDeep = Deep; _colorsPrimed = true;
        }
        else
        {
            double k = 1 - Math.Exp(-Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.2) / 0.22);
            _dCore = Lerp(_dCore, Core, k); _dEdge = Lerp(_dEdge, Edge, k); _dDeep = Lerp(_dDeep, Deep, k);
        }
        _lastFrame = now;
        var core = _dCore; var edge = _dEdge; var deep = _dDeep;
        bool busy = Mood != OrbMood.Idle;
        // Idle: a slow 5 s breath. Thinking/speaking: a quicker, deeper pulse.
        double breath = busy
            ? 1 + 0.07 * Math.Sin(t * 2 * Math.PI / (Mood == OrbMood.Speaking ? 0.9 : 1.1))
            : 1 + 0.035 * Math.Sin(t * 2 * Math.PI / 5.0);
        double r = baseR * breath;

        // Soft glow: a large radial fade of the edge colour (no blur needed).
        if (GlowReach > 0)
        {
            double gr = r * GlowReach;
            var glow = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(WithAlpha(edge, busy ? 0.55 : 0.42), r / gr * 0.92),
                    new GradientStop(WithAlpha(edge, busy ? 0.18 : 0.12), (r / gr + 1) / 2),
                    new GradientStop(WithAlpha(edge, 0), 1),
                }
            };
            context.DrawEllipse(glow, null, center, gr, gr);
        }

        // Thinking/speaking: two rings drift outward and fade, half a cycle apart.
        if (busy && Animate)
        {
            for (int i = 0; i < 2; i++)
            {
                double p = ((t / 1.6) + i * 0.5) % 1.0;
                double rr = baseR * (1 + 1.2 * p);
                var pen = new Pen(new SolidColorBrush(WithAlpha(edge, 0.6 * (1 - p))), 1.5);
                context.DrawEllipse(null, pen, center, rr, rr);
            }
        }

        // The orb itself: light core near the top-left, warm edge, deep rim.
        var body = new RadialGradientBrush
        {
            Center = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.75, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.75, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(core, 0),
                new GradientStop(edge, 0.62),
                new GradientStop(deep, 1),
            }
        };
        context.DrawEllipse(body, null, center, r, r);
    }
}

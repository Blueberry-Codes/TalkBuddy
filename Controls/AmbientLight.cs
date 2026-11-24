using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace TalkBuddy.Controls;

/// <summary>
/// The soul's light in the room (Hearth): soft pools of the current soul's glow colour that drift
/// very slowly behind everything, the way firelight moves on a wall. It is the one decorative
/// element in the design, so it stays dim.
/// <list type="bullet">
/// <item>Changing <see cref="Glow"/> crossfades to the new soul's colour.</item>
/// <item><see cref="Focus"/> is where the light gathers (the big orb on an empty page, the header
/// orb during a conversation); it glides there instead of jumping.</item>
/// <item><see cref="Mood"/> brightens the light a little while the soul is thinking or writing.</item>
/// <item><see cref="Animate"/> off (Gentle Animations) keeps the light still and makes changes instant.</item>
/// </list>
/// Drawn with radial gradients on a slow timer (15 fps is plenty for motion this gentle), and paused
/// while the window is minimised.
/// </summary>
public sealed class AmbientLight : Control
{
    public static readonly StyledProperty<Color> GlowProperty =
        AvaloniaProperty.Register<AmbientLight, Color>(nameof(Glow), Color.Parse("#FF9F45"));
    public static readonly StyledProperty<Color> CoreProperty =
        AvaloniaProperty.Register<AmbientLight, Color>(nameof(Core), Color.Parse("#FFE2B5"));
    public static readonly StyledProperty<Point> LightFocusProperty =
        AvaloniaProperty.Register<AmbientLight, Point>(nameof(LightFocus), new Point(0.5, 0.0));
    public static readonly StyledProperty<OrbMood> MoodProperty =
        AvaloniaProperty.Register<AmbientLight, OrbMood>(nameof(Mood), OrbMood.Idle);
    public static readonly StyledProperty<bool> AnimateProperty =
        AvaloniaProperty.Register<AmbientLight, bool>(nameof(Animate), true);
    /// <summary>Overall strength, 0 to 1 (themes like High Contrast turn the light off).</summary>
    public static readonly StyledProperty<double> StrengthProperty =
        AvaloniaProperty.Register<AmbientLight, double>(nameof(Strength), 1.0);

    public Color Glow { get => GetValue(GlowProperty); set => SetValue(GlowProperty, value); }
    public Color Core { get => GetValue(CoreProperty); set => SetValue(CoreProperty, value); }
    public Point LightFocus { get => GetValue(LightFocusProperty); set => SetValue(LightFocusProperty, value); }
    public OrbMood Mood { get => GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    public bool Animate { get => GetValue(AnimateProperty); set => SetValue(AnimateProperty, value); }
    public double Strength { get => GetValue(StrengthProperty); set => SetValue(StrengthProperty, value); }

    // What is actually drawn: eased toward the targets every frame.
    private Color _glow, _core;
    private Point _focus;
    private double _level;          // kindles from 0 at first show
    private double _moodLift;
    private bool _primed;
    private DispatcherTimer? _timer;
    private readonly DateTime _start = DateTime.UtcNow;
    private DateTime _last = DateTime.UtcNow;

    public AmbientLight()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_primed)
        {
            _glow = Glow; _core = Core; _focus = LightFocus;
            _level = Animate ? 0 : 1;
            _primed = true;
        }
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
        if (change.Property == AnimateProperty || change.Property == IsVisibleProperty)
        {
            if (!Animate) Settle();
            UpdateTimer();
        }
        else if (!Animate && (change.Property == GlowProperty || change.Property == CoreProperty
                 || change.Property == LightFocusProperty || change.Property == MoodProperty || change.Property == StrengthProperty))
        {
            Settle();
            InvalidateVisual();
        }
    }

    /// <summary>Jump straight to the targets (used when motion is off).</summary>
    private void Settle()
    {
        _glow = Glow; _core = Core; _focus = LightFocus; _level = 1;
        _moodLift = Mood == OrbMood.Idle ? 0 : 1;
        InvalidateVisual();
    }

    private void UpdateTimer()
    {
        bool want = Animate && IsVisible && this.IsAttachedToVisualTree();
        if (want && _timer is null)
        {
            _last = DateTime.UtcNow;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(66), DispatcherPriority.Render, (_, _) => Tick());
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

    private void Tick()
    {
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized }) return;
        var now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _last).TotalSeconds, 0, 0.25);
        _last = now;

        // Exponential easing toward each target: colour over ~1.2 s, position over ~1.6 s.
        double kColor = 1 - Math.Exp(-dt / 0.35);
        double kMove = 1 - Math.Exp(-dt / 0.5);
        _glow = Lerp(_glow, Glow, kColor);
        _core = Lerp(_core, Core, kColor);
        _focus = new Point(_focus.X + (LightFocus.X - _focus.X) * kMove, _focus.Y + (LightFocus.Y - _focus.Y) * kMove);
        _level += (1 - _level) * (1 - Math.Exp(-dt / 0.6));
        double moodTarget = Mood == OrbMood.Idle ? 0 : 1;
        _moodLift += (moodTarget - _moodLift) * (1 - Math.Exp(-dt / 0.45));
        InvalidateVisual();
    }

    private static Color Lerp(Color a, Color b, double k) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * k), (byte)Math.Round(a.R + (b.R - a.R) * k),
        (byte)Math.Round(a.G + (b.G - a.G) * k), (byte)Math.Round(a.B + (b.B - a.B) * k));

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    private static void Pool(DrawingContext ctx, Point center, double rx, double ry, Color c, double alpha)
    {
        if (alpha <= 0.002) return;
        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(WithAlpha(c, alpha), 0),
                new GradientStop(WithAlpha(c, alpha * 0.55), 0.35),
                new GradientStop(WithAlpha(c, alpha * 0.18), 0.7),
                new GradientStop(WithAlpha(c, 0), 1),
            }
        };
        ctx.DrawEllipse(brush, null, center, rx, ry);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0 || Strength <= 0) return;
        double t = Animate ? (DateTime.UtcNow - _start).TotalSeconds : 0;
        double s = Strength * _level * (1 + 0.28 * _moodLift);
        // A slow shared "breath" so the room feels alive without anything visibly moving.
        double breath = Animate ? 1 + 0.06 * Math.Sin(t * 2 * Math.PI / 9.0) : 1;
        double span = Math.Max(w, h);

        // 1. The main pool, gathered around the presence.
        var main = new Point(w * (_focus.X + 0.025 * Math.Sin(t / 7.3)), h * (_focus.Y + 0.02 * Math.Cos(t / 8.9)));
        Pool(context, main, span * 0.62 * breath, span * 0.48 * breath, _glow, 0.20 * s);
        // 2. A warmer, smaller heart of the light.
        Pool(context, main, span * 0.26, span * 0.2, _core, 0.07 * s);
        // 3. Reflected light low on the far walls, drifting on their own slow cycles.
        Pool(context, new Point(w * (0.08 + 0.04 * Math.Sin(t / 11.0)), h * (1.02 + 0.03 * Math.Cos(t / 13.0))),
            span * 0.42, span * 0.30, _glow, 0.085 * s);
        Pool(context, new Point(w * (0.96 + 0.03 * Math.Cos(t / 12.0)), h * (0.62 + 0.06 * Math.Sin(t / 10.0))),
            span * 0.30, span * 0.36, _glow, 0.05 * s);
    }
}

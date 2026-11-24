using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace TalkBuddy.Helpers;

/// <summary>
/// The app's motion vocabulary (Hearth): a few short, purposeful animations that answer what the
/// person just did, plus one orchestrated "kindle" moment at launch. Everything checks
/// <see cref="Enabled"/>, which follows the Gentle Animations setting, so motion-sensitive people
/// get a completely still interface.
/// Animations use <see cref="FillMode.None"/> and end on the control's normal values, so nothing
/// is left holding an animated value that would override later code (a dimmed panel, say).
/// </summary>
internal static class Motion
{
    /// <summary>Off = no animations anywhere (the Gentle Animations setting).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Fast in, soft landing: the curve for things arriving.</summary>
    public static readonly Easing Arrive = new SplineEasing(0.16, 1.0, 0.3, 1.0);

    /// <summary>A gentle symmetric curve for colour and light changes.</summary>
    public static readonly Easing Drift = new SplineEasing(0.45, 0.0, 0.25, 1.0);

    /// <summary>A popup or menu blooms out from where it was opened.</summary>
    public static Task Bloom(Visual v, double fromScale = 0.95, double fromY = -6, int ms = 190)
    {
        if (!Enabled) return Task.CompletedTask;
        return Run(v, ms, 0, Arrive,
            (0, [(Visual.OpacityProperty, 0.0), (ScaleTransform.ScaleXProperty, fromScale), (ScaleTransform.ScaleYProperty, fromScale), (TranslateTransform.YProperty, fromY)]),
            (1, [(Visual.OpacityProperty, 1.0), (ScaleTransform.ScaleXProperty, 1.0), (ScaleTransform.ScaleYProperty, 1.0), (TranslateTransform.YProperty, 0.0)]));
    }

    /// <summary>Something new settles into place: fades in while rising a few pixels.</summary>
    public static Task Rise(Visual v, double fromY = 12, int ms = 340, int delayMs = 0)
    {
        if (!Enabled) return Task.CompletedTask;
        return Run(v, ms, delayMs, Arrive,
            (0, [(Visual.OpacityProperty, 0.0), (TranslateTransform.YProperty, fromY)]),
            (1, [(Visual.OpacityProperty, 1.0), (TranslateTransform.YProperty, 0.0)]));
    }

    /// <summary>A plain fade in (tooltips, overlays).</summary>
    public static Task FadeIn(Visual v, int ms = 140, int delayMs = 0)
    {
        if (!Enabled) return Task.CompletedTask;
        return Run(v, ms, delayMs, Drift,
            (0, [(Visual.OpacityProperty, 0.0)]),
            (1, [(Visual.OpacityProperty, 1.0)]));
    }

    /// <summary>The launch moment: the orb kindles from a small, dim spark to full size.</summary>
    public static Task Kindle(Visual v, int ms = 1100)
    {
        if (!Enabled) return Task.CompletedTask;
        return Run(v, ms, 0, Arrive,
            (0, [(Visual.OpacityProperty, 0.0), (ScaleTransform.ScaleXProperty, 0.55), (ScaleTransform.ScaleYProperty, 0.55)]),
            (0.35, [(Visual.OpacityProperty, 1.0)]),
            (1, [(Visual.OpacityProperty, 1.0), (ScaleTransform.ScaleXProperty, 1.0), (ScaleTransform.ScaleYProperty, 1.0)]));
    }

    /// <summary>A soft swell and settle (a soul switching in).</summary>
    public static Task Pulse(Visual v, double peak = 1.12, int ms = 620)
    {
        if (!Enabled) return Task.CompletedTask;
        return Run(v, ms, 0, Drift,
            (0, [(ScaleTransform.ScaleXProperty, 1.0), (ScaleTransform.ScaleYProperty, 1.0)]),
            (0.4, [(ScaleTransform.ScaleXProperty, peak), (ScaleTransform.ScaleYProperty, peak)]),
            (1, [(ScaleTransform.ScaleXProperty, 1.0), (ScaleTransform.ScaleYProperty, 1.0)]));
    }

    /// <summary>A short "nope" shake for refused input.</summary>
    public static Task Nudge(Visual v)
    {
        if (!Enabled) return Task.CompletedTask;
        return Run(v, 320, 0, new LinearEasing(),
            (0, [(TranslateTransform.XProperty, 0.0)]),
            (0.2, [(TranslateTransform.XProperty, -6.0)]),
            (0.45, [(TranslateTransform.XProperty, 5.0)]),
            (0.7, [(TranslateTransform.XProperty, -3.0)]),
            (1, [(TranslateTransform.XProperty, 0.0)]));
    }

    private static async Task Run(Visual v, int ms, int delayMs, Easing easing,
        params (double Cue, (AvaloniaProperty Property, object Value)[] Setters)[] frames)
    {
        var anim = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(ms),
            Delay = TimeSpan.FromMilliseconds(delayMs),
            Easing = easing,
            FillMode = delayMs > 0 ? FillMode.Backward : FillMode.None,
        };
        foreach (var (cue, setters) in frames)
        {
            var kf = new KeyFrame { Cue = new Cue(cue) };
            foreach (var (p, value) in setters) kf.Setters.Add(new Setter(p, value));
            anim.Children.Add(kf);
        }
        try { await anim.RunAsync(v); }
        catch { /* a control closing mid-animation is fine */ }
    }
}

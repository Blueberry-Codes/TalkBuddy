using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace TalkBuddy.Helpers;

/// <summary>
/// Tool windows (Settings, Souls, the Lightbox, Memory, Help, Bring to life...) open as ordinary
/// windows: never modal, never owned, each with its own taskbar button. Every window behind them
/// stays usable, and none of them is pinned on top of another. They open centred over the window
/// that asked for them, kept on that window's screen.
/// Short questions (rename, "allow this tool?", the pickers) stay as dialogs on purpose.
/// The main window closes its tool windows when it closes (<see cref="CloseAllFrom"/>); a tool
/// window can ask <see cref="IsClosingWithApp"/> to tell that apart from the user closing it.
/// </summary>
internal static class ToolWindows
{
    // Each open tool window and the window it belongs to (a tool opened from another tool belongs
    // to the same main window), so closing a main window closes only its own tools.
    private static readonly Dictionary<Window, Window> _roots = new();
    private static readonly HashSet<Window> _closingWithApp = new();

    /// <summary>Shows <paramref name="window"/> as an ordinary window centred over <paramref name="near"/>.</summary>
    public static void Show(Window window, Window? near)
    {
        window.ShowInTaskbar = true;
        if (near is not null && Centre(window, near) is { } position)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = position;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var root = near is null ? window : _roots.TryGetValue(near, out var r) ? r : near;
        _roots[window] = root;
        window.Closed += (_, _) => { _roots.Remove(window); _closingWithApp.Remove(window); };
        window.Show();
    }

    /// <summary>Brings an open tool window to the front (restoring it if minimised). False when there's none.</summary>
    public static bool Bring(Window? window)
    {
        if (window is null || !window.IsVisible) return false;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        return true;
    }

    /// <summary>True while the main window is closing this tool window because the app is quitting.</summary>
    public static bool IsClosingWithApp(Window window) => _closingWithApp.Contains(window);

    /// <summary>
    /// Closes every tool window that belongs to <paramref name="root"/>. Returns false when one of
    /// them stayed open (it asked about unsaved changes), so the caller can wait for the answer.
    /// </summary>
    public static bool CloseAllFrom(Window root)
    {
        var mine = _roots.Where(p => ReferenceEquals(p.Value, root)).Select(p => p.Key).ToList();
        // Newest first, so a tool opened from another tool closes before the one it came from.
        mine.Reverse();
        foreach (var w in mine)
        {
            _closingWithApp.Add(w);
            try { w.Close(); } catch { }
            if (w.IsVisible) _closingWithApp.Remove(w);   // it said "wait": it isn't closing after all
        }
        return mine.All(w => !w.IsVisible);
    }

    // Centred over the window it came from, kept inside that window's screen.
    private static PixelPoint? Centre(Window window, Window near)
    {
        try
        {
            if (!near.IsVisible) return null;
            double width = window.Width, height = window.Height;
            if (double.IsNaN(width) || double.IsNaN(height))
            {
                // Sized to its content: measure it first
                window.Measure(new Size(double.IsNaN(width) ? double.PositiveInfinity : width,
                                        double.IsNaN(height) ? double.PositiveInfinity : height));
                if (double.IsNaN(width)) width = window.DesiredSize.Width;
                if (double.IsNaN(height)) height = window.DesiredSize.Height;
            }
            if (width <= 0 || height <= 0) return null;

            var screen = near.Screens.ScreenFromWindow(near) ?? near.Screens.Primary;
            double scale = screen?.Scaling ?? near.DesktopScaling;
            int w = (int)Math.Round(width * scale), h = (int)Math.Round(height * scale);
            int nearW = (int)Math.Round(near.Bounds.Width * scale), nearH = (int)Math.Round(near.Bounds.Height * scale);
            int x = near.Position.X + (nearW - w) / 2;
            int y = near.Position.Y + (nearH - h) / 2;
            if (screen is not null)
            {
                var wa = screen.WorkingArea;
                x = Math.Clamp(x, wa.X, Math.Max(wa.X, wa.Right - w));
                y = Math.Clamp(y, wa.Y, Math.Max(wa.Y, wa.Bottom - h));
            }
            return new PixelPoint(x, y);
        }
        catch { return null; }
    }
}

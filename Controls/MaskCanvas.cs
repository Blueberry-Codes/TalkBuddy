using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace TalkBuddy.Controls;

/// <summary>
/// A brush layer that sits exactly over a Stretch="Uniform" photo (same Margin) and lets the
/// user paint the area to change for inpainting. Left button paints, right button erases (or
/// toggle <see cref="EraseMode"/>). The mask lives in a small SkiaSharp bitmap at "working"
/// resolution (long side up to 1024) and is shown as a translucent pink overlay.
/// </summary>
public sealed class MaskCanvas : Control
{
    private const int WorkLongSide = 1024;
    private const int MaxUndo = 20;
    private static readonly SKColor Tint = new(255, 64, 129, 150);

    private SKBitmap? _mask;            // Bgra8888 premul; alpha > 0 = painted
    private WriteableBitmap? _view;     // what Render() draws
    private readonly LinkedList<SKBitmap> _undo = new();
    private Point? _last, _hover;
    private bool _painting, _strokeErase;

    /// <summary>Brush radius in on-screen pixels.</summary>
    public double BrushRadius { get; set; } = 24;
    public bool EraseMode { get; set; }
    public bool HasMask { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public event Action? MaskChanged;

    public MaskCanvas()
    {
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
    }

    /// <summary>Starts a fresh, empty mask for a photo of the given pixel size (0 x 0 = no photo).</summary>
    public void Reset(int photoWidth, int photoHeight)
    {
        ClearUndo();
        _mask?.Dispose(); _mask = null;
        _view?.Dispose(); _view = null;
        HasMask = false;
        if (photoWidth > 0 && photoHeight > 0)
        {
            double s = Math.Min(1.0, WorkLongSide / (double)Math.Max(photoWidth, photoHeight));
            int w = Math.Max(1, (int)Math.Round(photoWidth * s)), h = Math.Max(1, (int)Math.Round(photoHeight * s));
            _mask = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            _mask.Erase(SKColors.Transparent);
            _view = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            Publish();
        }
        InvalidateVisual();
        MaskChanged?.Invoke();
    }

    public void Clear()
    {
        if (_mask is null || !HasMask) return;
        PushUndo();
        _mask.Erase(SKColors.Transparent);
        Publish();
        Changed();
    }

    public void Undo()
    {
        if (_mask is null || _undo.Last is not { } last) return;
        _undo.RemoveLast();
        _mask.Dispose();
        _mask = last.Value;
        Publish();
        Changed();
    }

    /// <summary>The painted area as a PNG: white where painted, black elsewhere (working resolution).</summary>
    public byte[]? ExportMaskPng()
    {
        if (_mask is null || !HasMask) return null;
        var src = _mask.Pixels;
        var gray = new SKColor[src.Length];
        for (int i = 0; i < src.Length; i++) gray[i] = src[i].Alpha > 0 ? SKColors.White : SKColors.Black;
        using var bmp = new SKBitmap(new SKImageInfo(_mask.Width, _mask.Height, SKColorType.Bgra8888, SKAlphaType.Opaque)) { Pixels = gray };
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // ── Painting ──────────────────────────────────────────────────────────

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_mask is null) return;
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed && !pt.Properties.IsRightButtonPressed) return;
        _strokeErase = EraseMode || pt.Properties.IsRightButtonPressed;
        PushUndo();
        _painting = true;
        _last = pt.Position;
        e.Pointer.Capture(this);
        StrokeTo(pt.Position);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        _hover = pos;
        if (_painting) StrokeTo(pos);
        else InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_painting) return;
        _painting = false;
        e.Pointer.Capture(null);
        Changed();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_painting) { _painting = false; Changed(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    private void StrokeTo(Point to)
    {
        if (_mask is null || _last is not { } from) return;
        var r = ImageRect();
        if (r.Width <= 0 || r.Height <= 0) return;
        float scale = (float)(_mask.Width / r.Width);
        SKPoint ToMask(Point p) => new((float)((p.X - r.X) * scale), (float)((p.Y - r.Y) * scale));

        using (var canvas = new SKCanvas(_mask))
        using (var paint = new SKPaint
        {
            IsAntialias = true,
            Color       = Tint,
            // Src (not SrcOver) so overlapping strokes keep one even tint instead of piling up.
            BlendMode   = _strokeErase ? SKBlendMode.Clear : SKBlendMode.Src,
        })
        {
            var a = ToMask(from); var b = ToMask(to);
            var radius = (float)(BrushRadius * scale);
            if (a == b)
            {
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawCircle(a, radius, paint);
            }
            else
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = radius * 2;
                paint.StrokeCap = SKStrokeCap.Round;
                canvas.DrawLine(a, b, paint);
            }
        }
        _last = to;
        Publish();
    }

    // ── Rendering ─────────────────────────────────────────────────────────

    public override void Render(DrawingContext context)
    {
        // Transparent fill makes the whole area hit-testable for pointer events.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_view is null) return;
        context.DrawImage(_view, new Rect(0, 0, _view.PixelSize.Width, _view.PixelSize.Height), ImageRect());
        if (_hover is { } h && IsEffectivelyEnabled)
        {
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), 3), h, BrushRadius, BrushRadius);
            context.DrawEllipse(null, new Pen(Brushes.White, 1.5), h, BrushRadius, BrushRadius);
        }
    }

    /// <summary>Where a Stretch="Uniform" image of the mask's shape lands inside this control.</summary>
    private Rect ImageRect()
    {
        if (_mask is null || Bounds.Width <= 0 || Bounds.Height <= 0) return default;
        double s = Math.Min(Bounds.Width / _mask.Width, Bounds.Height / _mask.Height);
        double w = _mask.Width * s, h = _mask.Height * s;
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    private void Publish()
    {
        if (_mask is null || _view is null) return;
        using (var fb = _view.Lock())
        {
            int rowLen = Math.Min(_mask.RowBytes, fb.RowBytes);
            var row = new byte[rowLen];
            var src = _mask.GetPixels();
            for (int y = 0; y < _mask.Height; y++)
            {
                Marshal.Copy(src + y * _mask.RowBytes, row, 0, rowLen);
                Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, rowLen);
            }
        }
        InvalidateVisual();
    }

    private void Changed()
    {
        HasMask = false;
        if (_mask is not null)
        {
            var span = _mask.GetPixelSpan();
            for (int i = 3; i < span.Length; i += 4)
                if (span[i] != 0) { HasMask = true; break; }
        }
        MaskChanged?.Invoke();
    }

    private void PushUndo()
    {
        if (_mask is null) return;
        _undo.AddLast(_mask.Copy());
        while (_undo.Count > MaxUndo) { _undo.First!.Value.Dispose(); _undo.RemoveFirst(); }
    }

    private void ClearUndo()
    {
        foreach (var b in _undo) b.Dispose();
        _undo.Clear();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _painting = false;
    }
}

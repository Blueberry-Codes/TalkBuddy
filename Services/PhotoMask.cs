using System;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace TalkBuddy.Services;

/// <summary>
/// Pure SkiaSharp helpers for "Paint an Area" (inpainting) in Image Studio's Edit Photo mode.
/// No UI and no native image inference here, so everything is testable on its own.
/// Mask convention (matches stable-diffusion.cpp): white = repaint this area, black = keep.
/// </summary>
public static class PhotoMask
{
    /// <summary>Decodes a painted mask PNG, resizes it to <paramref name="width"/> x <paramref name="height"/>
    /// and makes it strictly black/white as a Gray8 bitmap (any paint at all counts as "repaint").</summary>
    public static SKBitmap LoadBinaryMask(byte[] png, int width, int height)
    {
        using var decoded = SKBitmap.Decode(png) ?? throw new InvalidOperationException("The painted area couldn't be read.");
        using var sized = (decoded.Width == width && decoded.Height == height
            ? decoded.Copy()
            : decoded.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
            ?? throw new InvalidOperationException("The painted area couldn't be resized for this edit size.");
        var src = sized.Pixels;
        var bytes = new byte[width * height];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = src[i].Red > 32 ? (byte)255 : (byte)0;
        return FromBytes(bytes, width, height, SKColorType.Gray8);
    }

    /// <summary>True if any pixel of a Gray8/Alpha8 mask is set.</summary>
    public static bool HasAnyPaint(SKBitmap mask)
    {
        foreach (var b in mask.GetPixelSpan()) if (b != 0) return true;
        return false;
    }

    /// <summary>
    /// Fills the masked area of <paramref name="src"/> from its surroundings (a blur pyramid that only
    /// samples unmasked pixels), so the model starts from "background" instead of the thing being
    /// removed. Same idea as the "fill" masked-content option in other SD tools.
    /// </summary>
    public static SKBitmap Prefill(SKBitmap src, SKBitmap mask)
    {
        int w = src.Width, h = src.Height;
        var m = mask.GetPixelSpan();
        var px = src.Pixels;

        // The photo with a transparent hole where the mask is painted.
        var holed = new SKColor[w * h];
        long r = 0, g = 0, b = 0, n = 0;
        for (int i = 0; i < holed.Length; i++)
        {
            if (m[i] > 127) { holed[i] = SKColors.Transparent; continue; }
            var c = px[i];
            holed[i] = new SKColor(c.Red, c.Green, c.Blue, 255);
            r += c.Red; g += c.Green; b += c.Blue; n++;
        }
        var mean = n > 0 ? new SKColor((byte)(r / n), (byte)(g / n), (byte)(b / n)) : SKColors.Gray;

        using var hole = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul)) { Pixels = holed };
        var result = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(mean);
        // Coarse to fine: each blurred layer only contains surrounding colours (the hole is
        // transparent), and drawing it over the previous layer lets finer detail win wherever
        // enough real pixels are nearby.
        float longSide = Math.Max(w, h);
        foreach (var div in new[] { 6f, 12f, 24f, 48f })
        {
            var sigma = Math.Max(1f, longSide / div);
            using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma) };
            canvas.DrawBitmap(hole, 0, 0, paint);
        }
        canvas.DrawBitmap(hole, 0, 0); // untouched pixels stay sharp
        return result;
    }

    /// <summary>
    /// Pastes <paramref name="generated"/> into <paramref name="original"/> only where the mask is painted,
    /// with a soft edge, at the original's full resolution. Unpainted areas come back pixel-perfect.
    /// </summary>
    public static SKBitmap Composite(SKBitmap original, SKBitmap generated, SKBitmap mask, SKRectI region = default, float featherFraction = 0.006f)
    {
        // The generated image covers `region` of the original (the whole photo when region is empty).
        if (region.IsEmpty) region = new SKRectI(0, 0, original.Width, original.Height);
        int W = region.Width, H = region.Height, ox = region.Left, oy = region.Top;
        var feather = Math.Max(1f, Math.Max(W, H) * featherFraction);

        using var smallAlpha = FromBytes(mask.GetPixelSpan().ToArray(), mask.Width, mask.Height, SKColorType.Alpha8);
        using var alpha = new SKBitmap(new SKImageInfo(W, H, SKColorType.Alpha8, SKAlphaType.Premul));
        using (var c = new SKCanvas(alpha))
        {
            c.Clear(SKColors.Transparent);
            // Grow the painted area by about one feather width first, so the soft edge falls
            // outside what was painted and the painted region itself is fully replaced.
            using var grow = new SKPaint { ImageFilter = SKImageFilter.CreateDilate((int)Math.Ceiling(feather), (int)Math.Ceiling(feather)) };
            using var grown = new SKBitmap(new SKImageInfo(W, H, SKColorType.Alpha8, SKAlphaType.Premul));
            using (var gc = new SKCanvas(grown)) { gc.Clear(SKColors.Transparent); using var smallImage = SKImage.FromBitmap(smallAlpha); gc.DrawImage(smallImage, new SKRect(0, 0, W, H), new SKSamplingOptions(SKCubicResampler.Mitchell), grow); }
            using var soften = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(feather, feather) };
            c.DrawBitmap(grown, 0, 0, soften);
        }

        // Generated image scaled up to full size.
        using var genFull = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(genFull))
        {
            using var generatedImage = SKImage.FromBitmap(generated);
            c.DrawImage(generatedImage, new SKRect(0, 0, W, H), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }

        var output = new SKBitmap(new SKImageInfo(original.Width, original.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(output)) c.DrawBitmap(original, 0, 0);

        // Per-pixel blend. (Skia draws alpha-only A8 images as *coverage*, so a DstIn draw would
        // skip zero-alpha pixels instead of clearing them; blending by hand avoids that trap.)
        var a = alpha.GetPixelSpan();
        var g = genFull.GetPixelSpan();
        var o = output.Bytes;   // managed copy; written back below
        int aRow = alpha.RowBytes, cRow = output.RowBytes, gRow = genFull.RowBytes;
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int m = a[y * aRow + x];
                if (m == 0) continue;
                int oi = (y + oy) * cRow + (x + ox) * 4, gi = y * gRow + x * 4;
                for (int k = 0; k < 4; k++)
                    o[oi + k] = (byte)((o[oi + k] * (255 - m) + g[gi + k] * m + 127) / 255);
            }
        }
        Marshal.Copy(o, 0, output.GetPixels(), o.Length);
        return output;
    }

    /// <summary>
    /// The part of the photo to actually edit: the painted area's bounding box plus surrounding
    /// context (so the model sees what the fill must blend with), at least 256 px per side where
    /// the photo allows, clamped to the photo. Null when nothing is painted.
    /// </summary>
    public static SKRectI? ContextRegion(SKBitmap mask)
    {
        int w = mask.Width, h = mask.Height, row = mask.RowBytes;
        var m = mask.GetPixelSpan();
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            int rowStart = y * row;
            for (int x = 0; x < w; x++)
            {
                if (m[rowStart + x] == 0) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < 0) return null;

        int bw = maxX - minX + 1, bh = maxY - minY + 1;
        int pad = Math.Max(64, (int)(Math.Max(bw, bh) * 0.35));
        int left = minX - pad, top = minY - pad, right = maxX + 1 + pad, bottom = maxY + 1 + pad;

        // Grow tiny regions to a usable minimum, centred on the paint.
        static (int a, int b) Grow(int a, int b, int min, int limit)
        {
            int need = Math.Min(min, limit) - (b - a);
            if (need > 0) { a -= need / 2; b += need - need / 2; }
            if (a < 0) { b -= a; a = 0; }
            if (b > limit) { a -= b - limit; b = limit; }
            return (Math.Max(0, a), Math.Min(limit, b));
        }
        (left, right) = Grow(left, right, 256, w);
        (top, bottom) = Grow(top, bottom, 256, h);
        return new SKRectI(left, top, right, bottom);
    }

    /// <summary>Crops a Gray8 mask to <paramref name="region"/> and resizes it to the generation size, kept strictly 0/255.</summary>
    public static SKBitmap CropMask(SKBitmap fullMask, SKRectI region, int width, int height)
    {
        using var sub = new SKBitmap();
        if (!fullMask.ExtractSubset(sub, region)) throw new InvalidOperationException("Couldn't crop the painted area.");
        using var copy = sub.Copy() ?? throw new InvalidOperationException("Couldn't crop the painted area.");
        using var sized = copy.Resize(new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            ?? throw new InvalidOperationException("Couldn't resize the painted area.");
        var src = sized.GetPixelSpan();
        int row = sized.RowBytes;
        var bytes = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bytes[y * width + x] = src[y * row + x] > 0 ? (byte)255 : (byte)0;
        return FromBytes(bytes, width, height, SKColorType.Gray8);
    }

    private static SKBitmap FromBytes(byte[] bytes, int width, int height, SKColorType type)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, type, SKAlphaType.Premul));
        var rowBytes = bmp.RowBytes;
        var dst = bmp.GetPixels();
        for (int y = 0; y < height; y++)
            Marshal.Copy(bytes, y * width, dst + y * rowBytes, width);
        return bmp;
    }
}

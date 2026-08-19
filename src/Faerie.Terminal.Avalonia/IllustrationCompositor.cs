using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Faerie.Presentation;

namespace Faerie.Terminal.Avalonia;

/// <summary>
/// Loads a background still plus an optional magenta-keyed sprite and paints them into one bitmap.
/// Overlay specs use <see cref="RoomArt.OverlaySeparator"/>.
/// </summary>
internal static class IllustrationCompositor
{
    /// <summary>Fraction of a standing sprite drawn below the still.</summary>
    internal const double StandBottomClip = 0.12;

    /// <summary>
    /// Fraction of a sitting sprite drawn below the still. Between a full-figure crop and a bust crop.
    /// </summary>
    internal const double SitBottomClip = 0.32;

    /// <summary>Fraction of the sprite drawn past the right edge (tucked into the side).</summary>
    internal const double SideClip = 0.10;

    /// <summary>
    /// min(R,B)−G at or above this is treated as key (generated “magenta” is dusty fuchsia,
    /// not <c>#FF00FF</c>).
    /// </summary>
    internal const int HardChroma = 72;

    /// <summary>Below this, the pixel is kept as character.</summary>
    internal const int KeepChroma = 18;

    public static bool TrySplit(string spec, out string background, out string overlay)
    {
        int i = spec.IndexOf(RoomArt.OverlaySeparator, StringComparison.Ordinal);
        if (i <= 0)
        {
            background = spec;
            overlay = "";
            return false;
        }

        background = spec[..i];
        overlay = spec[(i + RoomArt.OverlaySeparator.Length)..];
        return overlay.Length > 0;
    }

    public static Bitmap Composite(Bitmap background, Bitmap overlay, string overlaySpec)
    {
        WriteableBitmap dest = ToBgra(background);
        using WriteableBitmap sprite = KeyMagenta(overlay);
        Blit(dest, sprite, SpriteDest(dest.PixelSize, sprite.PixelSize, IsSitOverlay(overlaySpec)));
        return dest;
    }

    internal static bool IsSitOverlay(string spec) =>
        spec.Contains("-sit-", StringComparison.OrdinalIgnoreCase);

    internal static Rect SpriteDest(PixelSize background, PixelSize sprite, bool sit)
    {
        double maxH = background.Height * (sit ? 1.22 : 1.20);
        double maxW = background.Width * (sit ? 0.44 : 0.50);
        double bottomClip = sit ? SitBottomClip : StandBottomClip;
        double aspect = sprite.Width / (double)Math.Max(1, sprite.Height);
        double h = maxH;
        double w = h * aspect;
        if (w > maxW)
        {
            w = maxW;
            h = w / aspect;
        }

        double x = background.Width - w * (1.0 - SideClip);
        double y = background.Height - h * (1.0 - bottomClip);
        return new Rect(x, y, w, h);
    }

    /// <summary>0 = drop as key, 255 = keep. Generated plates are ~<c>(230, 10, 220)</c>, not #FF00FF.</summary>
    internal static byte MagentaAlpha(int r, int g, int b)
    {
        int chroma = Math.Min(r, b) - g;
        if (chroma >= HardChroma) return 0;
        if (chroma <= KeepChroma) return 255;
        return (byte)(255 * (HardChroma - chroma) / (HardChroma - KeepChroma));
    }

    internal static WriteableBitmap KeyMagenta(Bitmap source)
    {
        WriteableBitmap wb = ToBgra(source);
        using ILockedFramebuffer fb = wb.Lock();
        int width = fb.Size.Width;
        int height = fb.Size.Height;
        int stride = fb.RowBytes;
        byte[] row = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            IntPtr line = fb.Address + y * stride;
            Marshal.Copy(line, row, 0, stride);
            for (int x = 0; x < width; x++)
            {
                int i = x * 4;
                int b = row[i];
                int g = row[i + 1];
                int r = row[i + 2];
                int a = MagentaAlpha(r, g, b);
                if (a == 0)
                {
                    r = g = b = 0;
                }
                else
                {
                    Despill(ref r, ref g, ref b);
                }

                row[i] = (byte)b;
                row[i + 1] = (byte)g;
                row[i + 2] = (byte)r;
                row[i + 3] = (byte)a;
            }

            Marshal.Copy(row, 0, line, stride);
        }

        return wb;
    }

    private static void Despill(ref int r, ref int g, ref int b)
    {
        int chroma = Math.Min(r, b) - g;
        if (chroma <= 0) return;
        int spill = Math.Min(chroma, 96);
        r = Math.Max(0, r - spill);
        b = Math.Max(0, b - spill);
        g = Math.Min(255, g + spill / 4);
    }

    private static void Blit(WriteableBitmap dest, WriteableBitmap sprite, Rect destRect)
    {
        using ILockedFramebuffer dstFb = dest.Lock();
        using ILockedFramebuffer sprFb = sprite.Lock();
        int destW = dstFb.Size.Width;
        int destH = dstFb.Size.Height;
        int sprW = sprFb.Size.Width;
        int sprH = sprFb.Size.Height;
        int destStride = dstFb.RowBytes;
        int sprStride = sprFb.RowBytes;

        int x0 = Math.Max(0, (int)Math.Floor(destRect.X));
        int y0 = Math.Max(0, (int)Math.Floor(destRect.Y));
        int x1 = Math.Min(destW, (int)Math.Ceiling(destRect.Right));
        int y1 = Math.Min(destH, (int)Math.Ceiling(destRect.Bottom));
        if (x1 <= x0 || y1 <= y0 || destRect.Width <= 0 || destRect.Height <= 0)
            return;

        byte[] sprPixels = new byte[sprStride * sprH];
        for (int y = 0; y < sprH; y++)
            Marshal.Copy(sprFb.Address + y * sprStride, sprPixels, y * sprStride, sprStride);

        byte[] destRow = new byte[destStride];
        for (int y = y0; y < y1; y++)
        {
            IntPtr destLine = dstFb.Address + y * destStride;
            Marshal.Copy(destLine, destRow, 0, destStride);
            for (int x = x0; x < x1; x++)
            {
                double u = (x + 0.5 - destRect.X) / destRect.Width;
                double v = (y + 0.5 - destRect.Y) / destRect.Height;
                if (u < 0 || u >= 1 || v < 0 || v >= 1) continue;

                int sx = Math.Clamp((int)(u * sprW), 0, sprW - 1);
                int sy = Math.Clamp((int)(v * sprH), 0, sprH - 1);
                int si = sy * sprStride + sx * 4;
                int sa = sprPixels[si + 3];
                if (sa == 0) continue;

                int di = x * 4;
                if (sa == 255)
                {
                    destRow[di] = sprPixels[si];
                    destRow[di + 1] = sprPixels[si + 1];
                    destRow[di + 2] = sprPixels[si + 2];
                    destRow[di + 3] = 255;
                    continue;
                }

                int inv = 255 - sa;
                destRow[di] = (byte)((sprPixels[si] * sa + destRow[di] * inv) / 255);
                destRow[di + 1] = (byte)((sprPixels[si + 1] * sa + destRow[di + 1] * inv) / 255);
                destRow[di + 2] = (byte)((sprPixels[si + 2] * sa + destRow[di + 2] * inv) / 255);
                destRow[di + 3] = 255;
            }

            Marshal.Copy(destRow, 0, destLine, destStride);
        }
    }

    private static WriteableBitmap ToBgra(Bitmap source)
    {
        using var ms = new MemoryStream();
        source.Save(ms);
        ms.Position = 0;
        using WriteableBitmap decoded = WriteableBitmap.Decode(ms);
        var dest = new WriteableBitmap(
            decoded.PixelSize,
            decoded.Dpi,
            PixelFormats.Bgra8888,
            AlphaFormat.Unpremul);
        using ILockedFramebuffer src = decoded.Lock();
        using ILockedFramebuffer dst = dest.Lock();
        CopyToBgra(src, dst);
        return dest;
    }

    private static void CopyToBgra(ILockedFramebuffer src, ILockedFramebuffer dst)
    {
        int width = dst.Size.Width;
        int height = dst.Size.Height;
        int srcStride = src.RowBytes;
        int dstStride = dst.RowBytes;
        bool swapRb = src.Format == PixelFormats.Rgba8888;
        byte[] row = new byte[Math.Max(srcStride, dstStride)];
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(src.Address + y * srcStride, row, 0, srcStride);
            if (swapRb)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = x * 4;
                    (row[i], row[i + 2]) = (row[i + 2], row[i]);
                }
            }

            Marshal.Copy(row, 0, dst.Address + y * dstStride, Math.Min(dstStride, srcStride));
        }
    }
}

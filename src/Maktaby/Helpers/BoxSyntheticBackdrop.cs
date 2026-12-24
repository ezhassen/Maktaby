using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maktaby.Helpers;

/// <summary>
/// Deterministic procedural frosted-backdrop image for boxes with a blur radius but no custom
/// background image. Generates a tiny 96x96 Bgra32 bitmap (soft blobs + value noise blended
/// between the resolved box fill and lighter/darker accents), frozen and cached by color key so
/// repaints reuse it with no per-frame work or large allocations. Never captures the screen.
/// </summary>
internal static class BoxSyntheticBackdrop
{
    private const int Size = 96;
    private const int MaxEntries = 16;

    private static readonly Dictionary<ulong, BitmapSource> Cache = new();

    public static BitmapSource? Get(Color fill, Color fore)
    {
        ulong key = ((ulong)((fill.R << 16) | (fill.G << 8) | fill.B) << 24)
            | (uint)((fore.R << 16) | (fore.G << 8) | fore.B);

        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (Cache.Count >= MaxEntries)
        {
            Cache.Clear();
        }

        var bitmap = Build(fill, fore, unchecked((int)(key ^ (key >> 32))));
        Cache[key] = bitmap;
        return bitmap;
    }

    private static BitmapSource Build(Color fill, Color fore, int seed)
    {
        var pixels = new byte[Size * Size * 4];

        Color lightTarget = Colors.White;
        double fillLuma = Luma(fill);
        Color darkTarget = Luma(fore) < fillLuma ? fore : Colors.Black;

        // A handful of deterministic soft bokeh blobs (alternating light/dark) plus smooth
        // multi-octave value noise; centered around the fill color so average brightness stays close.
        const int blobCount = 5;
        var blobs = new (double X, double Y, double Radius, double Strength)[blobCount];
        uint state = unchecked((uint)seed) | 1u;
        for (int i = 0; i < blobCount; i++)
        {
            double bx = Next01(ref state) * Size;
            double by = Next01(ref state) * Size;
            double radius = Size * (0.16 + 0.16 * Next01(ref state));
            double strength = (i % 2 == 0 ? 1.0 : -1.0) * (0.18 + 0.15 * Next01(ref state));
            blobs[i] = (bx, by, radius, strength);
        }

        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                double value = 0.5;
                value += (ValueNoise(x / 26.0, y / 26.0, seed) - 0.5) * 0.55;
                value += (ValueNoise((x / 12.0) + 13.7, (y / 12.0) + 7.3, seed ^ 0x5bd1e995) - 0.5) * 0.28;
                value += Math.Sin((x * 0.09) + (y * 0.13) + (seed * 0.01)) * 0.05;

                for (int i = 0; i < blobCount; i++)
                {
                    double dx = x - blobs[i].X;
                    double dy = y - blobs[i].Y;
                    double r = blobs[i].Radius;
                    double g = Math.Exp(-(dx * dx + dy * dy) / (2 * r * r));
                    value += g * blobs[i].Strength;
                }

                value = Math.Clamp(value, 0.0, 1.0);
                Color target = value >= 0.5 ? lightTarget : darkTarget;
                double amount = Math.Abs(value - 0.5) * 0.9;

                int index = (y * Size + x) * 4;
                pixels[index] = Blend(fill.B, target.B, amount);
                pixels[index + 1] = Blend(fill.G, target.G, amount);
                pixels[index + 2] = Blend(fill.R, target.R, amount);
                pixels[index + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static double Next01(ref uint state)
    {
        state = unchecked((state * 1664525u) + 1013904223u);
        return (state >> 8) / 16777216.0;
    }

    private static byte Blend(byte from, byte to, double amount)
        => (byte)Math.Clamp(from + (to - from) * amount, 0.0, 255.0);

    private static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

    private static double ValueNoise(double x, double y, int seed)
    {
        int xi = (int)Math.Floor(x);
        int yi = (int)Math.Floor(y);
        double fx = x - xi;
        double fy = y - yi;
        double u = fx * fx * (3 - 2 * fx);
        double v = fy * fy * (3 - 2 * fy);

        double n00 = Hash01(xi, yi, seed);
        double n10 = Hash01(xi + 1, yi, seed);
        double n01 = Hash01(xi, yi + 1, seed);
        double n11 = Hash01(xi + 1, yi + 1, seed);

        double nx0 = n00 + (n10 - n00) * u;
        double nx1 = n01 + (n11 - n01) * u;
        return nx0 + (nx1 - nx0) * v;
    }

    private static double Hash01(int x, int y, int seed)
    {
        uint h = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 1274126177));
        h = unchecked((h ^ (h >> 13)) * 1274126177u);
        h ^= h >> 16;
        return (h & 0xFFFFFF) / 16777215.0;
    }
}

using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maktaby.Helpers;

/// <summary>
/// Loads and caches box background images by path + last-write + length. Missing or unreadable
/// files resolve to <c>null</c> silently (the background layer is simply cleared). Loaded images
/// use <see cref="BitmapCacheOption.OnLoad"/> and are frozen so the file is never locked and the
/// bitmap is safe to share between windows.
/// </summary>
internal static class BoxBackgroundImageCache
{
    private sealed record Entry(DateTime LastWriteUtc, long Length, ImageSource Image);

    private static readonly Dictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxEntries = 32;

    public static ImageSource? Get(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch
        {
            return null;
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                Cache.Remove(fullPath);
                return null;
            }

            DateTime write = info.LastWriteTimeUtc;
            long length = info.Length;
            if (Cache.TryGetValue(fullPath, out var cached) &&
                cached.LastWriteUtc == write && cached.Length == length)
            {
                return cached.Image;
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            if (Cache.Count >= MaxEntries)
            {
                Cache.Clear();
            }

            Cache[fullPath] = new Entry(write, length, bmp);
            return bmp;
        }
        catch
        {
            Cache.Remove(fullPath);
            return null;
        }
    }
}

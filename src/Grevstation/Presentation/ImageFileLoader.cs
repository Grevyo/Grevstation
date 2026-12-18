using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Grevstation.Presentation;

/// <summary>
/// Loads image files at no more than the size they are shown at. A 4000-pixel phone photo used
/// as an avatar would otherwise decode to ~50 MB on every redraw; this reads only the header for
/// the size, decodes down to <c>maxWidth</c>, and caches the frozen result until the file changes.
/// </summary>
public static class ImageFileLoader
{
    private const int CacheLimit = 192;
    private static readonly object Gate = new();
    private static readonly Dictionary<(string Path, int MaxWidth), (DateTime Written, long Length, BitmapSource Image)> Cache = new();

    public static BitmapSource? Load(string path, int maxWidth)
    {
        FileInfo file;
        try
        {
            file = new FileInfo(Path.GetFullPath(path));
            if (!file.Exists) return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }

        var key = (file.FullName.ToLowerInvariant(), maxWidth);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached) && cached.Written == file.LastWriteTimeUtc && cached.Length == file.Length)
                return cached.Image;
        }

        try
        {
            var uri = new Uri(file.FullName, UriKind.Absolute);
            int width;
            using (var header = file.OpenRead())
                width = BitmapFrame.Create(header, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (maxWidth > 0 && width > maxWidth) image.DecodePixelWidth = maxWidth;
            image.UriSource = uri;
            image.EndInit();
            image.Freeze();

            lock (Gate)
            {
                if (Cache.Count >= CacheLimit) Cache.Remove(Cache.Keys.First());
                Cache[key] = (file.LastWriteTimeUtc, file.Length, image);
            }

            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

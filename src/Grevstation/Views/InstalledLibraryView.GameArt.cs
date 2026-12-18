using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Grevstation.Presentation;

namespace Grevstation.Views;

/// <summary>
/// Cover art for My Games, loaded lazily. A library can hold well over a thousand games with
/// half-megabyte artwork each; decoding all of it on the UI thread every time the page opened froze
/// the shell for seconds and held over a gigabyte. Now each tile starts as its colour, art is
/// decoded on a worker thread at exactly the size the tile is drawn on this display, only for tiles
/// on or near the screen, and art far off screen is let go again.
/// </summary>
public partial class InstalledLibraryView
{
    private const int ArtDecodeConcurrency = 3;
    private static readonly SemaphoreSlim ArtDecodeGate = new(ArtDecodeConcurrency);
    private readonly Dictionary<Image, string> _lazyArt = new();
    private readonly HashSet<Image> _artLoading = new();
    private bool _artRefreshQueued;
    private bool _artScrollHooked;
    private int _artGeneration;

    /// <summary>Tiles whose art is currently decoded (for tests and diagnostics).</summary>
    internal int LoadedGameArtCount => _lazyArt.Keys.Count(image => image.Source is not null);

    /// <summary>Tiles that have lazily loaded art at all (for tests and diagnostics).</summary>
    internal int LazyGameArtCount => _lazyArt.Count;

    private FrameworkElement CreateLazyArtTile(string path, string? tileColor)
    {
        HookArtScroll();
        var host = AppArtworkFactory.CreateFullTile(string.Empty, tileColor);
        var image = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Opacity = 0
        };
        if (host is Border border) border.Child = image;
        _lazyArt[image] = path;
        return host;
    }

    private void ResetGameArt()
    {
        _artGeneration++;
        _lazyArt.Clear();
        _artLoading.Clear();
    }

    private void HookArtScroll()
    {
        if (_artScrollHooked) return;
        _artScrollHooked = true;
        LibraryScroll.ScrollChanged += (_, _) => ScheduleGameArtRefresh();
        IsVisibleChanged += (_, _) => ScheduleGameArtRefresh();
    }

    private void ScheduleGameArtRefresh()
    {
        if (_artRefreshQueued || _lazyArt.Count == 0) return;
        _artRefreshQueued = true;
        // After layout, so new tiles have positions.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _artRefreshQueued = false;
            RefreshGameArt();
        }));
    }

    private void RefreshGameArt()
    {
        if (!IsVisible || LibraryScroll.ViewportHeight <= 0) return;
        var viewport = LibraryScroll.ViewportHeight;
        // Load one screen ahead in each direction; release beyond three.
        var loadTop = -viewport;
        var loadBottom = viewport * 2;
        var keepTop = -viewport * 3;
        var keepBottom = viewport * 4;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var decodeWidth = (int)Math.Ceiling(DefaultThemeMetrics.AppTileWidth * Math.Max(1, dpi));

        foreach (var (image, path) in _lazyArt)
        {
            if (!image.IsVisible && image.Source is null) continue;
            double top;
            try
            {
                top = image.TransformToAncestor(LibraryScroll).Transform(new Point(0, 0)).Y;
            }
            catch (InvalidOperationException)
            {
                continue; // Not in the tree (yet).
            }

            var bottom = top + image.ActualHeight;
            if (bottom >= loadTop && top <= loadBottom)
            {
                if (image.Source is null && _artLoading.Add(image)) _ = LoadArtAsync(image, path, decodeWidth, _artGeneration);
            }
            else if ((bottom < keepTop || top > keepBottom) && image.Source is not null)
            {
                image.BeginAnimation(OpacityProperty, null);
                image.Opacity = 0;
                image.Source = null;
            }
        }
    }

    private async Task LoadArtAsync(Image image, string path, int decodeWidth, int generation)
    {
        BitmapSource? source;
        await ArtDecodeGate.WaitAsync();
        try
        {
            source = await Task.Run(() => ImageFileLoader.Load(path, decodeWidth));
        }
        finally
        {
            ArtDecodeGate.Release();
        }

        _artLoading.Remove(image);
        if (source is null || generation != _artGeneration || !_lazyArt.ContainsKey(image)) return;
        image.Source = source;
        image.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }
}

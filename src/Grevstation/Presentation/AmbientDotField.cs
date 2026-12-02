using System.Windows;
using System.Windows.Media;

namespace Grevstation.Presentation;

/// <summary>
/// The drifting, twinkling dots from grev.dad's background. Decoration only, so it stays cheap and
/// out of the way: about one dot per 16,000 px² (at most 90), drawn at up to 30 frames a second,
/// and fully stopped — no frame callback at all — while hidden, paused (Grevstation is behind a game
/// or minimised) or turned off with the Ambient background setting.
/// </summary>
public sealed class AmbientDotField : FrameworkElement
{
    private sealed class Dot
    {
        public double X, Y, Vx, Vy, Radius, Alpha, Twinkle;
        public Brush Fill = Brushes.White;
    }

    private const double FrameSeconds = 1.0 / 30;
    private readonly List<Dot> _dots = [];
    private readonly Random _random = new();
    private TimeSpan _lastFrame;
    private double _pending;
    private bool _hooked;
    private bool _isRunning;
    private bool _isPaused;
    private Color _accent = Color.FromRgb(125, 147, 255);

    public AmbientDotField()
    {
        IsHitTestVisible = false;
        Focusable = false;
        IsVisibleChanged += (_, _) => UpdateHook();
        SizeChanged += (_, _) => Populate();
    }

    /// <summary>Whether the dots move at all (the Ambient background setting with a Grid theme).</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set { _isRunning = value; UpdateHook(); InvalidateVisual(); }
    }

    /// <summary>Temporarily stop while the window is inactive; the dots resume where they were.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        set { _isPaused = value; UpdateHook(); }
    }

    /// <summary>The theme accent; most dots take this colour, the rest the site's violet, cyan and white.</summary>
    public Color Accent
    {
        get => _accent;
        set { if (_accent == value) return; _accent = value; Populate(); }
    }

    private Color[] Palette => [_accent, Lighten(_accent), Color.FromRgb(194, 125, 255), Color.FromRgb(69, 209, 255), Colors.White];

    private static Color Lighten(Color c) => Color.FromRgb((byte)((c.R + 255) / 2), (byte)((c.G + 255) / 2), (byte)((c.B + 255) / 2));

    private void Populate()
    {
        _dots.Clear();
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var palette = Palette;
        var count = (int)Math.Min(90, ActualWidth * ActualHeight / 16000);
        for (var i = 0; i < count; i++)
        {
            var color = palette[_random.Next(palette.Length)];
            var fill = new SolidColorBrush(color);
            fill.Freeze();
            _dots.Add(new Dot
            {
                X = _random.NextDouble() * ActualWidth,
                Y = _random.NextDouble() * ActualHeight,
                Vx = (_random.NextDouble() - .5) * 13,
                Vy = (_random.NextDouble() - .5) * 13 - 2.4,
                Radius = _random.NextDouble() * 1.5 + .6,
                Alpha = (_random.NextDouble() * .45 + .2) * .85,
                Twinkle = _random.NextDouble() * Math.PI * 2,
                Fill = fill
            });
        }
        InvalidateVisual();
    }

    private void UpdateHook()
    {
        var want = _isRunning && !_isPaused && IsVisible;
        if (want == _hooked) return;
        _hooked = want;
        if (want)
        {
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
        }
        else CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        if (_lastFrame == TimeSpan.Zero) { _lastFrame = now; return; }
        var dt = Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;
        _pending += dt;
        if (_pending < FrameSeconds) return;
        Step(_pending);
        _pending = 0;
        InvalidateVisual();
    }

    /// <summary>Moves every dot by <paramref name="seconds"/>, wandering slightly and wrapping at the edges.</summary>
    internal void Step(double seconds)
    {
        double w = ActualWidth, h = ActualHeight;
        foreach (var dot in _dots)
        {
            dot.Vx += (_random.NextDouble() - .5) * 2.7 * seconds;
            dot.Vy += (_random.NextDouble() - .5) * 2.7 * seconds;
            var speed = Math.Sqrt(dot.Vx * dot.Vx + dot.Vy * dot.Vy);
            if (speed > 22) { dot.Vx *= 22 / speed; dot.Vy *= 22 / speed; }
            dot.X += dot.Vx * seconds;
            dot.Y += dot.Vy * seconds;
            dot.Twinkle += 1.2 * seconds;
            if (dot.X < -10) dot.X = w + 10; else if (dot.X > w + 10) dot.X = -10;
            if (dot.Y < -10) dot.Y = h + 10; else if (dot.Y > h + 10) dot.Y = -10;
        }
    }

    internal int DotCount => _dots.Count;

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var dot in _dots)
        {
            // Twinkle between 50% and 100% of each dot's own brightness, like the site.
            dc.PushOpacity(dot.Alpha * (.75 + Math.Sin(dot.Twinkle) * .25));
            dc.DrawEllipse(dot.Fill, null, new Point(dot.X, dot.Y), dot.Radius, dot.Radius);
            dc.Pop();
        }
    }
}

using System.Windows;
using System.Windows.Media;

namespace Grevstation.Presentation;

/// <summary>
/// The drifting, twinkling dots from grev.dad's background. Decoration only, so it stays cheap and
/// out of the way: about one dot per 16,000 px² (at most 90). It has no clock of its own: the shell's
/// ambient timer calls <see cref="Advance"/> a few times a second, so it never makes WPF render at
/// the display's full refresh rate. Nothing moves while hidden, paused (Grevstation is behind a game
/// or minimised) or turned off with the Ambient background setting.
/// </summary>
public sealed class AmbientDotField : FrameworkElement
{
    private sealed class Dot
    {
        public double X, Y, Vx, Vy, Radius, Alpha, Twinkle;
        public Color Color = Colors.White;
    }

    private readonly List<Dot> _dots = [];
    private readonly Random _random = new();
    private bool _isRunning;
    private bool _isPaused;
    private Color _accent = Color.FromRgb(125, 147, 255);

    public AmbientDotField()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SizeChanged += (_, _) => Populate();
    }

    /// <summary>Whether the dots move at all (the Ambient background setting with a Grid theme).</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set { _isRunning = value; InvalidateVisual(); }
    }

    /// <summary>Temporarily stop while the window is inactive; the dots resume where they were.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        set => _isPaused = value;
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
        _brushes.Clear();
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var palette = Palette;
        var count = (int)Math.Min(90, ActualWidth * ActualHeight / 16000);
        for (var i = 0; i < count; i++)
        {
            var color = palette[_random.Next(palette.Length)];
            _dots.Add(new Dot
            {
                X = _random.NextDouble() * ActualWidth,
                Y = _random.NextDouble() * ActualHeight,
                Vx = (_random.NextDouble() - .5) * 13,
                Vy = (_random.NextDouble() - .5) * 13 - 2.4,
                Radius = _random.NextDouble() * 1.5 + .6,
                Alpha = (_random.NextDouble() * .45 + .2) * .85,
                Twinkle = _random.NextDouble() * Math.PI * 2,
                Color = color
            });
        }
        InvalidateVisual();
    }

    /// <summary>One frame from the shell's ambient timer: moves and redraws the dots if they are running.</summary>
    public void Advance(double seconds)
    {
        if (!_isRunning || _isPaused || !IsVisible || _dots.Count == 0) return;
        Step(Math.Min(0.25, seconds));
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

    // Brightness is baked into each brush's alpha rather than pushed with PushOpacity: every
    // PushOpacity is its own off-screen layer, and 90 of them per frame at 4K kept an RTX 3070 about
    // 30% busy. 32 alpha steps per colour are indistinguishable from smooth on dots this small.
    private const int AlphaSteps = 32;
    private readonly Dictionary<(Color Color, int Step), SolidColorBrush> _brushes = new();

    private SolidColorBrush BrushFor(Color color, double opacity)
    {
        var step = (int)Math.Round(Math.Clamp(opacity, 0, 1) * AlphaSteps);
        if (_brushes.TryGetValue((color, step), out var brush)) return brush;
        brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255.0 * step / AlphaSteps), color.R, color.G, color.B));
        brush.Freeze();
        _brushes[(color, step)] = brush;
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var dot in _dots)
        {
            // Twinkle between 50% and 100% of each dot's own brightness, like the site.
            var opacity = dot.Alpha * (.75 + Math.Sin(dot.Twinkle) * .25);
            dc.DrawEllipse(BrushFor(dot.Color, opacity), null, new Point(dot.X, dot.Y), dot.Radius, dot.Radius);
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Grevstation.Profiles;

namespace Grevstation.Views;

/// <summary>
/// Animated scenes for profile tile art, in the spirit of a player card: a run through a forest,
/// a ball crossing a pitch, a plane over a skyline, the Grev logo bouncing like an old DVD player
/// and more. Every scene is drawn from simple shapes in a 400 × 200 space and scaled to fill
/// whatever it sits in (a tile or the whole profile backdrop). Animations are capped at 30 fps
/// and only run while the scene is on screen.
/// </summary>
public static class ProfileTileScenes
{
    public const double W = 400;
    public const double H = 200;
    private const int FrameRate = 30;

    public static IReadOnlyList<(ProfileTileScene Scene, string Name, string Description)> Choices { get; } =
    [
        (ProfileTileScene.None, "No scene", "Use the banner or your own picture"),
        (ProfileTileScene.ForestRun, "Forest Run", "Darting through the trees"),
        (ProfileTileScene.Football, "Matchday", "A ball flying across the pitch"),
        (ProfileTileScene.SkylineFlight, "Skyline Flight", "A plane in the clouds past the towers"),
        (ProfileTileScene.NightSky, "Night Sky", "Moonlit mountains and shooting stars"),
        (ProfileTileScene.Beach, "Beach", "Sun, waves and a swaying palm"),
        (ProfileTileScene.GrevBounce, "Grev Bounce", "The Grev logo bounces like an old DVD player"),
        (ProfileTileScene.NeonHighway, "Neon Highway", "A retro sunset over a racing grid"),
        (ProfileTileScene.RainCity, "Storm City", "Rain and lightning over the city"),
        (ProfileTileScene.Warp, "Warp Speed", "Stars streaking past"),
        (ProfileTileScene.Underwater, "Deep Blue", "Bubbles, light and a passing fish"),
        (ProfileTileScene.Racing, "Full Throttle", "A car tearing down the road")
    ];

    public static ProfileTileScene Parse(string? value) =>
        Enum.TryParse<ProfileTileScene>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : ProfileTileScene.None;

    public static string ToWire(ProfileTileScene scene) => scene.ToString().ToLowerInvariant();

    /// <summary>The scene, sized to fill its parent, or null for None.</summary>
    public static FrameworkElement? Create(ProfileTileScene scene, Color accent)
    {
        if (scene == ProfileTileScene.None) return null;
        var builder = new Builder();
        switch (scene)
        {
            case ProfileTileScene.ForestRun: builder.ForestRun(); break;
            case ProfileTileScene.Football: builder.Football(); break;
            case ProfileTileScene.SkylineFlight: builder.SkylineFlight(); break;
            case ProfileTileScene.NightSky: builder.NightSky(); break;
            case ProfileTileScene.Beach: builder.Beach(); break;
            case ProfileTileScene.GrevBounce: builder.GrevBounce(accent); break;
            case ProfileTileScene.NeonHighway: builder.NeonHighway(); break;
            case ProfileTileScene.RainCity: builder.RainCity(); break;
            case ProfileTileScene.Warp: builder.Warp(); break;
            case ProfileTileScene.Underwater: builder.Underwater(); break;
            case ProfileTileScene.Racing: builder.Racing(); break;
            default: return null;
        }
        return builder.Finish();
    }

    private sealed class Builder
    {
        private readonly Canvas _canvas = new() { Width = W, Height = H, ClipToBounds = true };
        private readonly List<Action> _starts = [];
        private readonly List<Action> _stops = [];
        private readonly Random _random = new(7);

        public FrameworkElement Finish()
        {
            var view = new Viewbox { Stretch = Stretch.UniformToFill, Child = _canvas, IsHitTestVisible = false };
            view.Loaded += (_, _) => _starts.ForEach(start => start());
            view.Unloaded += (_, _) => _stops.ForEach(stop => stop());
            return view;
        }

        // ---- drawing helpers ------------------------------------------------------------------

        private static Color C(byte r, byte g, byte b, byte a = 255) => Color.FromArgb(a, r, g, b);
        private static SolidColorBrush B(byte r, byte g, byte b, byte a = 255) => new(C(r, g, b, a));

        private static LinearGradientBrush Vertical(params (Color Color, double Offset)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            foreach (var (color, offset) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
            return brush;
        }

        private static RadialGradientBrush Glow(Color color) =>
            new(color, Color.FromArgb(0, color.R, color.G, color.B));

        private T Add<T>(T element, Panel? into = null) where T : UIElement
        {
            (into ?? _canvas).Children.Add(element);
            return element;
        }

        private Rectangle Rect(double x, double y, double w, double h, Brush fill, Panel? into = null)
        {
            var rect = new Rectangle { Width = w, Height = h, Fill = fill };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            return Add(rect, into);
        }

        private Ellipse Oval(double cx, double cy, double rx, double ry, Brush fill, Panel? into = null)
        {
            var oval = new Ellipse { Width = rx * 2, Height = ry * 2, Fill = fill };
            Canvas.SetLeft(oval, cx - rx);
            Canvas.SetTop(oval, cy - ry);
            return Add(oval, into);
        }

        private Path Shape(string data, Brush? fill, Panel? into = null, Brush? stroke = null, double thickness = 0)
        {
            var path = new Path { Data = Geometry.Parse(data), Fill = fill, Stroke = stroke, StrokeThickness = thickness };
            return Add(path, into);
        }

        private Canvas Layer(Panel? into = null) => Add(new Canvas { Width = W, Height = H }, into);

        private void Run(Animatable target, DependencyProperty property, AnimationTimeline timeline)
        {
            Timeline.SetDesiredFrameRate(timeline, FrameRate);
            _starts.Add(() => target.BeginAnimation(property, timeline));
            _stops.Add(() => target.BeginAnimation(property, null));
        }

        private void Run(UIElement target, DependencyProperty property, AnimationTimeline timeline)
        {
            Timeline.SetDesiredFrameRate(timeline, FrameRate);
            _starts.Add(() => target.BeginAnimation(property, timeline));
            _stops.Add(() => target.BeginAnimation(property, null));
        }

        private static DoubleAnimation Loop(double from, double to, double seconds, double begin = 0, bool reverse = false, IEasingFunction? ease = null) =>
            new(from, to, TimeSpan.FromSeconds(seconds))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                AutoReverse = reverse,
                BeginTime = TimeSpan.FromSeconds(begin),
                EasingFunction = ease
            };

        private static DoubleAnimationUsingKeyFrames Keys(double seconds, double begin, params (double Time, double Value)[] frames)
        {
            var animation = new DoubleAnimationUsingKeyFrames
            {
                RepeatBehavior = RepeatBehavior.Forever,
                Duration = TimeSpan.FromSeconds(seconds),
                BeginTime = TimeSpan.FromSeconds(begin)
            };
            foreach (var (time, value) in frames)
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time))));
            return animation;
        }

        private static readonly SineEase Smooth = new() { EasingMode = EasingMode.EaseInOut };

        /// <summary>A strip twice the scene's width that slides left forever: draw the first half
        /// with <paramref name="draw"/> (x from 0 to W) and it is repeated seamlessly.</summary>
        private void Scroller(double seconds, Action<Canvas, double> draw, double top = 0)
        {
            var strip = new Canvas { Width = W * 2, Height = H };
            Canvas.SetTop(strip, top);
            draw(strip, 0);
            draw(strip, W);
            var move = new TranslateTransform();
            strip.RenderTransform = move;
            _canvas.Children.Add(strip);
            Run(move, TranslateTransform.XProperty, Loop(0, -W, seconds));
        }

        private double Next(double min, double max) => min + _random.NextDouble() * (max - min);

        // ---- scenes ---------------------------------------------------------------------------

        public void ForestRun()
        {
            Rect(0, 0, W, H, Vertical((C(0x0E, 0x2A, 0x2C), 0), (C(0x3E, 0x6B, 0x52), 0.55), (C(0xC9, 0xD8, 0x9A), 1)));
            // Low sun through the trees.
            Oval(300, 120, 90, 90, Glow(C(0xFF, 0xF1, 0xC0, 0xB0)));
            foreach (var (seconds, colour, minHeight, maxHeight, count, trunk) in new[]
                     {
                         (16.0, C(0x24, 0x4A, 0x3E), 60.0, 110.0, 14, false),
                         (7.0, C(0x16, 0x33, 0x2A), 90.0, 150.0, 9, false),
                         (2.6, C(0x0A, 0x18, 0x14), 0.0, 0.0, 4, true)
                     })
            {
                var seeds = Enumerable.Range(0, count).Select(_ => (X: Next(0, W), Height: Next(minHeight, maxHeight), Width: Next(18, 34))).ToArray();
                Scroller(seconds, (strip, offset) =>
                {
                    foreach (var tree in seeds)
                    {
                        if (trunk)
                        {
                            // Near trunks rush past the camera.
                            Rect(offset + tree.X, -10, tree.Width * 1.6, H + 20, new SolidColorBrush(colour), strip);
                        }
                        else
                        {
                            var x = offset + tree.X;
                            var top = H - 16 - tree.Height;
                            Shape(FormattableString.Invariant(
                                $"M{x},{H - 16} L{x + tree.Width / 2},{top} L{x + tree.Width},{H - 16} Z M{x + tree.Width * 0.15},{top + tree.Height * 0.45} L{x + tree.Width / 2},{top - 8} L{x + tree.Width * 0.85},{top + tree.Height * 0.45} Z"),
                                new SolidColorBrush(colour), strip);
                        }
                    }
                });
            }
            Rect(0, H - 18, W, 18, B(0x0B, 0x1C, 0x12));
            // Shafts of light flicker as trees pass in front of the sun.
            var shafts = Shape("M250,0 L290,0 L200,200 L130,200 Z M320,0 L345,0 L300,200 L255,200 Z", B(0xFF, 0xF4, 0xD0, 0x30));
            Run(shafts, UIElement.OpacityProperty, Keys(1.3, 0, (0, 0.4), (0.3, 1), (0.6, 0.3), (0.9, 0.9), (1.3, 0.4)));
        }

        public void Football()
        {
            Rect(0, 0, W, 46, Vertical((C(0x06, 0x0A, 0x14), 0), (C(0x14, 0x1C, 0x2C), 1)));
            // Crowd: rows of dots with camera flashes.
            for (var row = 0; row < 3; row++)
                for (var seat = 0; seat < 40; seat++)
                    Oval(seat * 10 + 5 + row * 3, 12 + row * 11, 3, 3, B(0x2A, 0x33, 0x4A));
            for (var flash = 0; flash < 7; flash++)
            {
                var light = Oval(Next(10, 390), Next(8, 38), 4, 4, B(255, 255, 255));
                light.Opacity = 0;
                Run(light, UIElement.OpacityProperty, Keys(Next(1.4, 3.2), Next(0, 2), (0, 0), (0.05, 1), (0.2, 0), (1, 0)));
            }
            Scroller(9, (strip, offset) =>
            {
                for (var stripe = 0; stripe < 8; stripe++)
                    Rect(offset + stripe * 50, 46, 50, H - 46, stripe % 2 == 0 ? B(0x2E, 0x8B, 0x3C) : B(0x27, 0x7A, 0x34), strip);
                Rect(offset + 199, 46, 2, H - 46, B(255, 255, 255, 200), strip);
                Shape(FormattableString.Invariant($"M{offset + 200},95 m-34,28 a34,22 0 1,0 68,0 a34,22 0 1,0 -68,0"), null, strip, B(255, 255, 255, 200), 2);
            });
            Rect(0, 46, W, 3, B(255, 255, 255, 210));
            Rect(0, H - 4, W, 2, B(255, 255, 255, 180));
            // Goal on the right.
            Shape("M372,92 L398,86 L398,170 L372,164 Z", B(255, 255, 255, 40), stroke: B(255, 255, 255, 230), thickness: 3);
            for (var line = 0; line < 5; line++) Rect(374 + line * 5, 90, 1, 76, B(255, 255, 255, 90));

            // The ball: an arcing strike across the pitch, spinning, with its shadow.
            var shadow = Oval(0, 0, 9, 3, B(0, 0, 0, 110));
            var ballGroup = new Canvas();
            Add(ballGroup);
            var ball = Oval(0, 0, 10, 10, B(250, 250, 250), ballGroup);
            var patch = Shape("M-4,-3 L0,-6 L4,-3 L2.5,2 L-2.5,2 Z M-9,1 L-6,0 L-5,5 L-8,6 Z M9,1 L6,0 L5,5 L8,6 Z", B(0x15, 0x15, 0x15), ballGroup);
            var spin = new RotateTransform();
            patch.RenderTransform = spin;
            var x = new TranslateTransform();
            var y = new TranslateTransform();
            ballGroup.RenderTransform = new TransformGroup { Children = { y, x } };
            var shadowX = new TranslateTransform();
            shadow.RenderTransform = shadowX;
            Canvas.SetTop(shadow, 176);
            Run(x, TranslateTransform.XProperty, Keys(3.2, 0, (0, -20), (2.6, 386), (3.2, 386)));
            Run(shadowX, TranslateTransform.XProperty, Keys(3.2, 0, (0, -20), (2.6, 386), (3.2, 386)));
            // Kept high in the frame so the strike reads above the player's name.
            Run(y, TranslateTransform.YProperty, Keys(3.2, 0, (0, 150), (0.7, 58), (1.4, 140), (1.9, 86), (2.6, 112), (3.2, 112)));
            Run(spin, RotateTransform.AngleProperty, Loop(0, 360, 0.5));
        }

        public void SkylineFlight()
        {
            Rect(0, 0, W, H, Vertical((C(0x3C, 0x7C, 0xD6), 0), (C(0x9C, 0xC8, 0xF0), 0.7), (C(0xF4, 0xDC, 0xB8), 1)));
            Oval(70, 40, 40, 40, Glow(C(0xFF, 0xFA, 0xE0, 0xD0)));
            void Clouds(Canvas strip, double offset, double y, double scale, byte alpha)
            {
                foreach (var cx in new[] { 40.0, 170, 290 })
                {
                    var x = offset + cx;
                    foreach (var (dx, dy, r) in new[] { (0.0, 0.0, 16.0), (16, -6, 20), (34, 0, 15), (20, 6, 18) })
                        Oval(x + dx * scale, y + dy * scale, r * scale * 1.4, r * scale, B(255, 255, 255, alpha), strip);
                }
            }
            Scroller(40, (strip, offset) => Clouds(strip, offset, 40, 0.8, 150));
            // Towers: two tall landmarks and a block skyline, windows lit.
            var city = B(0x1C, 0x2A, 0x44);
            foreach (var (x, w, h) in new[] { (150.0, 26.0, 150.0), (186, 22, 128), (120, 28, 70), (220, 40, 90), (268, 30, 60), (306, 44, 82), (360, 40, 56), (0, 50, 54), (56, 46, 76) })
            {
                Rect(x, H - h, w, h, city);
                for (var wy = H - h + 8; wy < H - 6; wy += 9)
                    for (var wx = x + 4; wx < x + w - 4; wx += 7)
                        if (_random.NextDouble() < 0.45) Rect(wx, wy, 3, 4, B(0xFF, 0xD9, 0x8A, 0xC0));
            }
            Shape("M163,50 L163,24 M197,72 L197,52", null, stroke: city, thickness: 2);
            Scroller(18, (strip, offset) => Clouds(strip, offset, 120, 1.1, 120));
            // The plane, banking slightly as it crosses.
            var plane = Shape("M0,0 L30,-2 L36,-6 L40,-6 L37,0 L40,2 L30,2 L18,10 L12,10 L18,2 L6,2 L2,6 L-2,6 L0,0 Z", B(0xF4, 0xF6, 0xFA));
            var trail = Rect(-120, 0, 120, 2, new LinearGradientBrush(C(255, 255, 255, 0), C(255, 255, 255, 180), 0));
            var px = new TranslateTransform();
            var py = new TranslateTransform();
            plane.RenderTransform = new TransformGroup { Children = { py, px } };
            trail.RenderTransform = new TransformGroup { Children = { py, px } };
            Run(px, TranslateTransform.XProperty, Loop(-60, 460, 9));
            Run(py, TranslateTransform.YProperty, Loop(78, 62, 2.2, reverse: true, ease: Smooth));
        }

        public void NightSky()
        {
            Rect(0, 0, W, H, Vertical((C(0x05, 0x07, 0x1A), 0), (C(0x1B, 0x16, 0x45), 0.65), (C(0x4A, 0x2A, 0x5C), 1)));
            for (var star = 0; star < 70; star++)
            {
                var dot = Oval(Next(0, W), Next(0, 130), Next(0.5, 1.4), Next(0.5, 1.4), B(255, 255, 255));
                Run(dot, UIElement.OpacityProperty, Loop(Next(0.2, 0.5), 1, Next(0.8, 2.6), Next(0, 2), reverse: true, ease: Smooth));
            }
            Oval(320, 46, 46, 46, Glow(C(0xD8, 0xE4, 0xFF, 0x70)));
            Oval(320, 46, 20, 20, B(0xF2, 0xF4, 0xFF));
            Oval(328, 40, 18, 18, B(0x12, 0x12, 0x38, 0x30));
            // A shooting star every few seconds.
            var meteor = Rect(0, 0, 70, 2, new LinearGradientBrush(C(255, 255, 255, 0), C(255, 255, 255, 255), 0));
            var meteorMove = new TranslateTransform();
            meteor.RenderTransform = new TransformGroup { Children = { new RotateTransform(22), meteorMove } };
            Run(meteorMove, TranslateTransform.XProperty, Keys(5.5, 1, (0, 40), (0.7, 300), (5.5, 300)));
            Run(meteorMove, TranslateTransform.YProperty, Keys(5.5, 1, (0, 10), (0.7, 110), (5.5, 110)));
            Run(meteor, UIElement.OpacityProperty, Keys(5.5, 1, (0, 0), (0.1, 1), (0.6, 1), (0.7, 0), (5.5, 0)));
            Shape("M0,200 L0,140 L50,110 L90,138 L150,92 L210,140 L250,120 L300,150 L350,104 L400,136 L400,200 Z", B(0x14, 0x10, 0x2C));
            Shape("M0,200 L0,166 L70,150 L130,172 L200,146 L270,170 L330,152 L400,168 L400,200 Z", B(0x0A, 0x08, 0x18));
            // Drifting mist for mood.
            Scroller(30, (strip, offset) =>
            {
                foreach (var cx in new[] { 60.0, 220, 340 }) Oval(offset + cx, 160, 90, 14, B(0xC8, 0xB8, 0xFF, 0x22), strip);
            });
        }

        public void Beach()
        {
            Rect(0, 0, W, H, Vertical((C(0xFF, 0x8A, 0x5B), 0), (C(0xFF, 0xC4, 0x7A), 0.5), (C(0xFF, 0xE3, 0xB0), 0.62)));
            var sun = Oval(250, 92, 58, 58, Glow(C(0xFF, 0xF2, 0xC0, 0xE0)));
            Run(sun, UIElement.OpacityProperty, Loop(0.75, 1, 2.6, reverse: true, ease: Smooth));
            Oval(250, 92, 24, 24, B(0xFF, 0xF6, 0xD8));
            Rect(0, 112, W, 52, Vertical((C(0x2A, 0x8F, 0xB8), 0), (C(0x1A, 0x5E, 0x8E), 1)));
            Rect(232, 112, 36, 52, B(0xFF, 0xE6, 0xA0, 0x60));
            foreach (var (seconds, y, alpha) in new[] { (7.0, 118.0, (byte)90), (4.5, 134, (byte)120), (3.0, 150, (byte)170) })
            {
                Scroller(seconds, (strip, offset) =>
                {
                    var data = FormattableString.Invariant($"M{offset},{y}");
                    for (var step = 0; step < 8; step++)
                        data += FormattableString.Invariant($" q12.5,-5 25,0 q12.5,5 25,0");
                    Shape(data, null, strip, B(255, 255, 255, alpha), 2);
                });
            }
            Shape("M0,200 L0,166 Q100,158 200,166 T400,164 L400,200 Z", B(0xF2, 0xD3, 0x96));
            var foam = Shape("M0,166 Q100,158 200,166 T400,164", null, stroke: B(255, 255, 255, 220), thickness: 3);
            Run(foam, UIElement.OpacityProperty, Loop(0.3, 1, 1.8, reverse: true, ease: Smooth));
            // A palm that sways in the breeze.
            var palm = new Canvas();
            Add(palm);
            Shape("M66,200 Q72,150 92,104 L97,106 Q80,152 76,200 Z", B(0x3A, 0x26, 0x18), palm);
            foreach (var leaf in new[] { "M94,104 Q60,90 34,108 Q64,96 94,106 Z", "M94,104 Q120,82 150,96 Q120,92 96,107 Z", "M94,104 Q86,72 60,62 Q88,78 96,104 Z", "M94,104 Q112,70 136,66 Q112,80 96,105 Z", "M94,104 Q70,110 56,134 Q76,114 95,106 Z" })
                Shape(leaf, B(0x1F, 0x4A, 0x2A), palm);
            var sway = new RotateTransform(0, 72, 200);
            palm.RenderTransform = sway;
            Run(sway, RotateTransform.AngleProperty, Loop(-2.5, 2.5, 2.4, reverse: true, ease: Smooth));
            // Gulls gliding.
            for (var gull = 0; gull < 3; gull++)
            {
                var bird = Shape("M0,0 Q5,-5 10,0 Q15,-5 20,0", null, stroke: B(0x40, 0x30, 0x30), thickness: 1.6);
                var flight = new TranslateTransform(0, 30 + gull * 14);
                bird.RenderTransform = flight;
                Run(flight, TranslateTransform.XProperty, Loop(-30 - gull * 60, 430, 11 + gull * 2));
            }
        }

        public void GrevBounce(Color accent)
        {
            Rect(0, 0, W, H, Vertical((C(0x05, 0x06, 0x0B), 0), (C(0x10, 0x12, 0x1C), 1)));
            const double size = 58;
            var logo = new BitmapImage();
            logo.BeginInit();
            logo.UriSource = new Uri("pack://application:,,,/Grevstation;component/Assets/Brand/GrevstationLogo.png");
            logo.DecodePixelWidth = 160;
            logo.CacheOption = BitmapCacheOption.OnLoad;
            logo.EndInit();
            logo.Freeze();

            // The logo's shape filled with a colour that changes every time it hits a side wall.
            var tint = new SolidColorBrush(accent);
            var mark = new Rectangle { Width = size, Height = size, Fill = tint, OpacityMask = new ImageBrush(logo) { Stretch = Stretch.Uniform } };
            var halo = Oval(size / 2, size / 2, size * 0.9, size * 0.9, Glow(Color.FromArgb(70, 255, 255, 255)));
            Add(mark);
            var x = new TranslateTransform();
            var y = new TranslateTransform();
            var move = new TransformGroup { Children = { x, y } };
            mark.RenderTransform = move;
            halo.RenderTransform = move;
            const double across = 3.4, down = 2.1;
            Run(x, TranslateTransform.XProperty, Loop(0, W - size, across, reverse: true));
            Run(y, TranslateTransform.YProperty, Loop(0, H - size, down, reverse: true));
            var colours = new[] { accent, C(0xFF, 0x4D, 0x6D), C(0x3C, 0xE0, 0x8A), C(0xFF, 0xC8, 0x3D), C(0xA8, 0x6B, 0xFF), C(0x3D, 0xC8, 0xFF) };
            var cycle = new ColorAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(across * colours.Length) };
            for (var hit = 0; hit < colours.Length; hit++)
                cycle.KeyFrames.Add(new DiscreteColorKeyFrame(colours[hit], KeyTime.FromTimeSpan(TimeSpan.FromSeconds(across * hit))));
            Run(tint, SolidColorBrush.ColorProperty, cycle);
            // Faint scanlines for the old-TV feel.
            for (var line = 0; line < H; line += 4) Rect(0, line, W, 1, B(255, 255, 255, 8));
        }

        public void NeonHighway()
        {
            Rect(0, 0, W, 110, Vertical((C(0x14, 0x05, 0x2E), 0), (C(0x6A, 0x12, 0x6E), 0.6), (C(0xFF, 0x4F, 0x8B), 1)));
            for (var star = 0; star < 30; star++) Oval(Next(0, W), Next(0, 60), 0.8, 0.8, B(255, 255, 255, 180));
            // Striped retro sun.
            var sun = new Canvas();
            Add(sun);
            Oval(200, 84, 46, 46, Vertical((C(0xFF, 0xE0, 0x5A), 0), (C(0xFF, 0x3D, 0x8B), 1)), sun);
            for (var band = 0; band < 5; band++) Rect(150, 92 + band * 5, 100, 1.2 + band * 0.6, B(0x6A, 0x12, 0x6E), sun);
            Run(sun, UIElement.OpacityProperty, Loop(0.85, 1, 1.6, reverse: true, ease: Smooth));
            Shape("M0,110 L40,84 L80,104 L130,70 L170,110 Z M230,110 L280,74 L320,100 L360,80 L400,104 L400,110 Z", B(0x1C, 0x06, 0x30), stroke: B(0xFF, 0x4F, 0xD8), thickness: 1);
            Rect(0, 110, W, 90, Vertical((C(0x10, 0x02, 0x20), 0), (C(0x05, 0x00, 0x0C), 1)));
            var grid = B(0xFF, 0x4F, 0xD8, 0xC0);
            for (var line = -10; line <= 10; line++)
                Shape(FormattableString.Invariant($"M{200 + line * 6},110 L{200 + line * 60},200"), null, stroke: grid, thickness: 1.2);
            // Horizontal lines rush toward the viewer.
            for (var index = 0; index < 6; index++)
            {
                var bar = Rect(0, 0, W, 1.6, grid);
                var moveY = new TranslateTransform();
                var stretch = new ScaleTransform(1, 1);
                bar.RenderTransform = new TransformGroup { Children = { stretch, moveY } };
                var phase = index / 6.0 * 1.2;
                var timing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
                Run(moveY, TranslateTransform.YProperty, Loop(110, 200, 1.2, phase, ease: timing));
                Run(stretch, ScaleTransform.ScaleYProperty, Loop(0.6, 2.2, 1.2, phase, ease: timing));
            }
            Rect(0, 108, W, 3, B(0xFF, 0x9A, 0xE8));
        }

        public void RainCity()
        {
            Rect(0, 0, W, H, Vertical((C(0x0B, 0x10, 0x1C), 0), (C(0x1E, 0x28, 0x3C), 1)));
            var flash = Rect(0, 0, W, H, B(0xD8, 0xE4, 0xFF));
            flash.Opacity = 0;
            Run(flash, UIElement.OpacityProperty, Keys(6.5, 1.5, (0, 0), (0.05, 0.75), (0.12, 0.05), (0.2, 0.6), (0.45, 0), (6.5, 0)));
            var bolt = Shape("M250,0 L238,40 L252,44 L232,96 L246,98 L224,150", null, stroke: B(0xF0, 0xF4, 0xFF), thickness: 2.5);
            bolt.Opacity = 0;
            Run(bolt, UIElement.OpacityProperty, Keys(6.5, 1.5, (0, 0), (0.05, 1), (0.25, 0.8), (0.4, 0), (6.5, 0)));
            foreach (var (x, w, h) in new[] { (0.0, 46.0, 120.0), (50, 34, 150), (90, 52, 96), (148, 30, 170), (184, 60, 110), (250, 40, 140), (296, 54, 100), (356, 44, 130) })
            {
                Rect(x, H - h, w, h, B(0x0A, 0x0E, 0x18));
                for (var wy = H - h + 8; wy < H - 6; wy += 10)
                    for (var wx = x + 5; wx < x + w - 5; wx += 8)
                        if (_random.NextDouble() < 0.35)
                        {
                            var window = Rect(wx, wy, 3, 5, B(0xFF, 0xD2, 0x7A, 0xD0));
                            if (_random.NextDouble() < 0.15) Run(window, UIElement.OpacityProperty, Loop(0.2, 1, Next(0.6, 2), reverse: true));
                        }
            }
            // Two layers of slanted rain falling at different speeds.
            foreach (var (seconds, alpha, count) in new[] { (0.9, (byte)70, 60), (0.55, (byte)130, 45) })
            {
                var drops = Enumerable.Range(0, count).Select(_ => (X: Next(-40, W), Y: Next(0, H))).ToArray();
                var rain = new Canvas { Width = W, Height = H * 2 };
                foreach (var offset in new[] { 0.0, H })
                    foreach (var drop in drops)
                        Shape(FormattableString.Invariant($"M{drop.X},{drop.Y + offset} l-4,12"), null, rain, B(0xC8, 0xD8, 0xF0, alpha), 1);
                var fall = new TranslateTransform();
                rain.RenderTransform = fall;
                Add(rain);
                Run(fall, TranslateTransform.YProperty, Loop(-H, 0, seconds));
            }
        }

        public void Warp()
        {
            Rect(0, 0, W, H, new RadialGradientBrush(C(0x1A, 0x10, 0x40), C(0x00, 0x00, 0x04)));
            for (var index = 0; index < 46; index++)
            {
                var angle = Next(0, 360);
                var streak = new Rectangle { Width = 24, Height = 1.6, Fill = new LinearGradientBrush(C(0xA0, 0xC8, 0xFF, 0), C(255, 255, 255, 255), 0) };
                Canvas.SetLeft(streak, W / 2);
                Canvas.SetTop(streak, H / 2);
                var outward = new TranslateTransform();
                var stretch = new ScaleTransform(0.2, 1);
                streak.RenderTransform = new TransformGroup { Children = { stretch, outward, new RotateTransform(angle) } };
                Add(streak);
                var seconds = Next(0.7, 1.4);
                var begin = Next(0, 1.4);
                var faster = new QuadraticEase { EasingMode = EasingMode.EaseIn };
                Run(outward, TranslateTransform.XProperty, Loop(4, 240, seconds, begin, ease: faster));
                Run(stretch, ScaleTransform.ScaleXProperty, Loop(0.2, 4, seconds, begin, ease: faster));
            }
            var core = Oval(W / 2, H / 2, 34, 34, Glow(C(0xB8, 0xD0, 0xFF, 0xA0)));
            Run(core, UIElement.OpacityProperty, Loop(0.5, 1, 0.5, reverse: true));
        }

        public void Underwater()
        {
            Rect(0, 0, W, H, Vertical((C(0x0C, 0x6A, 0x9E), 0), (C(0x06, 0x2E, 0x5A), 0.6), (C(0x02, 0x10, 0x24), 1)));
            var rays = Shape("M80,0 L120,0 L170,200 L90,200 Z M200,0 L225,0 L270,200 L215,200 Z M300,0 L340,0 L360,200 L300,200 Z", B(0xD8, 0xF4, 0xFF, 0x24));
            Run(rays, UIElement.OpacityProperty, Loop(0.35, 1, 3, reverse: true, ease: Smooth));
            Shape("M0,200 L0,180 Q60,170 120,182 T240,178 T400,184 L400,200 Z", B(0x0A, 0x1C, 0x20));
            for (var weed = 0; weed < 6; weed++)
            {
                var baseX = 20 + weed * 70 + Next(-10, 10);
                var plant = Shape(FormattableString.Invariant($"M{baseX},190 Q{baseX - 10},160 {baseX},130 Q{baseX + 10},110 {baseX + 2},90 L{baseX + 6},92 Q{baseX + 14},112 {baseX + 6},132 Q{baseX - 4},160 {baseX + 6},190 Z"), B(0x1A, 0x6A, 0x3E));
                var sway = new RotateTransform(0, baseX, 190);
                plant.RenderTransform = sway;
                Run(sway, RotateTransform.AngleProperty, Loop(-5, 5, Next(2, 3.2), Next(0, 1), reverse: true, ease: Smooth));
            }
            var fish = Shape("M0,0 Q16,-10 32,0 Q16,10 0,0 Z M30,0 L42,-8 L42,8 Z", B(0xFF, 0x9A, 0x3C));
            var swim = new TranslateTransform(0, 92);
            fish.RenderTransform = swim;
            Run(swim, TranslateTransform.XProperty, Loop(440, -60, 8));
            Run(swim, TranslateTransform.YProperty, Loop(88, 100, 1.4, reverse: true, ease: Smooth));
            for (var bubble = 0; bubble < 16; bubble++)
            {
                var size = Next(1.5, 4.5);
                var dot = Oval(Next(10, 390), 0, size, size, null!);
                dot.Fill = null;
                dot.Stroke = B(0xE0, 0xF8, 0xFF, 0xB0);
                dot.StrokeThickness = 0.8;
                var rise = new TranslateTransform();
                dot.RenderTransform = rise;
                var seconds = Next(3, 6);
                var begin = Next(0, 4);
                Run(rise, TranslateTransform.YProperty, Loop(205, -10, seconds, begin));
                Run(rise, TranslateTransform.XProperty, Loop(-3, 3, 0.8, begin, reverse: true, ease: Smooth));
            }
        }

        public void Racing()
        {
            Rect(0, 0, W, H, Vertical((C(0x1E, 0x2C, 0x52), 0), (C(0xF2, 0x8A, 0x4A), 0.62)));
            Scroller(24, (strip, offset) =>
                Shape(FormattableString.Invariant($"M{offset},124 L{offset + 60},96 L{offset + 120},116 L{offset + 200},88 L{offset + 280},118 L{offset + 340},100 L{offset + 400},124 Z"), B(0x30, 0x24, 0x40), strip));
            Rect(0, 122, W, 78, B(0x22, 0x22, 0x28));
            Rect(0, 122, W, 4, B(0xE0, 0x40, 0x40));
            Scroller(0.6, (strip, offset) =>
            {
                for (var dash = 0; dash < 5; dash++) Rect(offset + dash * 80, 168, 44, 4, B(0xF0, 0xF0, 0xF0), strip);
                for (var post = 0; post < 4; post++) Rect(offset + post * 100 + 20, 104, 4, 22, B(0xF0, 0xF0, 0xF0), strip);
            });
            // Speed streaks.
            for (var streak = 0; streak < 10; streak++)
            {
                var line = Rect(0, Next(130, 196), Next(30, 80), 1.2, B(255, 255, 255, 120));
                var zip = new TranslateTransform();
                line.RenderTransform = zip;
                Run(zip, TranslateTransform.XProperty, Loop(420, -100, Next(0.25, 0.5), Next(0, 0.5)));
            }
            // The car, bouncing on its suspension, wheels spinning.
            var car = new Canvas();
            Add(car);
            Shape("M100,150 L112,134 L150,128 L176,114 L226,114 L250,130 L292,136 L300,150 L300,158 L100,158 Z", B(0xE0, 0x24, 0x2C), car);
            Shape("M182,118 L222,118 L240,130 L172,130 Z", B(0x9C, 0xC8, 0xF0), car);
            Rect(110, 146, 190, 3, B(0xFF, 0xD0, 0x40), car);
            foreach (var cx in new[] { 136.0, 266 })
            {
                Oval(cx, 158, 14, 14, B(0x10, 0x10, 0x12), car);
                var spokes = Shape(FormattableString.Invariant($"M{cx - 8},158 L{cx + 8},158 M{cx},150 L{cx},166"), null, car, B(0xC0, 0xC0, 0xC8), 2);
                var spin = new RotateTransform(0, cx, 158);
                spokes.RenderTransform = spin;
                Run(spin, RotateTransform.AngleProperty, Loop(0, 360, 0.2));
            }
            // Smaller and to the right, clear of the player's name.
            var bounce = new TranslateTransform();
            car.RenderTransform = new TransformGroup { Children = { new ScaleTransform(0.75, 0.75), new TranslateTransform(110, 8), bounce } };
            Run(bounce, TranslateTransform.YProperty, Keys(0.5, 0, (0, 0), (0.1, -2), (0.25, 1), (0.5, 0)));
            Run(bounce, TranslateTransform.XProperty, Loop(-6, 6, 2.6, reverse: true, ease: Smooth));
        }
    }
}

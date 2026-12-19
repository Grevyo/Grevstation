using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Grevstation.Online;
using Grevstation.Presentation;
using Grevstation.Profiles;

namespace Grevstation.Views;

/// <summary>
/// The profile tile: how a player appears in friends lists, Who's Playing and at the top of their
/// own profile. It is the same shape and size as app and game tiles, drawn on the player's tile
/// art (a banner preset, a picture or an animated GIF) with their chosen tile animation.
/// </summary>
public static class ProfileTileView
{
    public const double TileWidth = DefaultThemeMetrics.AppTileWidth;
    public const double TileHeight = DefaultThemeMetrics.AppTileHeight;

    /// <summary>The element that holds a friend's unread-message count on their tile.</summary>
    public const string UnreadBadgeName = "UnreadBadge";

    public static Button Create(
        GrevDadFriend friend,
        FrameworkElement resources,
        Action<GrevDadFriend>? selected,
        bool isSelf = false,
        bool isBestFriend = false)
    {
        var card = friend.PublicCard ?? new GrevDadPublicCard();
        var frameThickness = card.Frame == "clean" ? new Thickness(0) : card.Frame == "double" ? new Thickness(5) : new Thickness(2);

        // Background/BorderBrush live in a Style (based on SharpTileButtonStyle) rather than as
        // local values, so the style's focus/hover triggers can still draw the controller focus ring.
        var style = new Style(typeof(Button), (Style)resources.FindResource("SharpTileButtonStyle"));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(72, 96, 142))));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, frameThickness));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));

        var root = new Grid { ClipToBounds = true };
        root.Children.Add(CreateArt(card, resources, animate: true));
        // Darken the lower half so the name always reads on any art.
        root.Children.Add(new System.Windows.Shapes.Rectangle
        {
            IsHitTestVisible = false,
            Fill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0, 0, 0, 0), 0.25),
                    new(Color.FromArgb(205, 0, 0, 0), 1)
                }, 90)
        });
        root.Children.Add(CreateDetails(friend, card, resources, isSelf, isBestFriend));
        root.Children.Add(CreateCornerChip(friend, isSelf, resources));
        root.Children.Add(new Border
        {
            Name = UnreadBadgeName,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Padding = new Thickness(8, 2, 8, 2),
            CornerRadius = new CornerRadius(10),
            Background = (Brush)resources.FindResource("AccentBrush"),
            Child = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
        });

        var button = new Button
        {
            Width = TileWidth,
            Height = TileHeight,
            Effect = PublicProfileCardStyle.FrameEffect(card.Frame),
            Margin = new Thickness(8),
            Style = style,
            Content = root,
            Tag = friend,
            ToolTip = isSelf ? "This is how your profile tile looks to your friends." : $"Open {friend.DisplayName}'s profile"
        };
        ShellTileMotion.Attach(button);
        if (selected is not null) button.Click += (_, _) => selected(friend);
        return button;
    }

    /// <summary>Shows (or hides, for zero) a friend's unread-message count on their tile.</summary>
    public static void SetUnread(Button tile, int unread)
    {
        if (tile.Content is not Grid root) return;
        var badge = root.Children.OfType<Border>().FirstOrDefault(child => child.Name == UnreadBadgeName);
        if (badge?.Child is not TextBlock text) return;
        text.Text = unread == 1 ? "1 new message" : $"{unread} new messages";
        badge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The tile's art on its own: banner preset or picture (an animated GIF plays), with the tile
    /// animation on top. The profile page uses it as the backdrop the tile bleeds into.
    /// </summary>
    public static FrameworkElement CreateArt(GrevDadPublicCard card, FrameworkElement resources, bool animate)
    {
        var host = new Grid { IsHitTestVisible = false, ClipToBounds = true };
        var art = new Grid { RenderTransformOrigin = new Point(0.5, 0.5) };
        art.Children.Add(new Border { Background = ProfileBannerCatalog.CreateBrush(card.Theme) });
        var accentColor = (resources.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.White;

        // An animated scene replaces the banner or picture.
        var scene = animate ? ProfileTileScenes.Create(ProfileTileScenes.Parse(card.Scene), accentColor) : null;
        var gif = scene is null && animate ? GifAnimation.TryLoad(card.LocalCoverFile, card.CoverMedia) : null;
        if (scene is not null)
        {
            art.Children.Add(scene);
        }
        else if (gif is not null)
        {
            var image = new Image { Stretch = Stretch.UniformToFill, Source = gif.Frames[0] };
            gif.Attach(image);
            art.Children.Add(image);
        }
        else
        {
            var cover = ProfileAvatarShapeStyle.TryLoadDataUrl(card.CoverMedia);
            if (cover is null && !string.IsNullOrWhiteSpace(card.LocalCoverFile) && File.Exists(card.LocalCoverFile))
            {
                try { cover = ImageFileLoader.Load(card.LocalCoverFile, 960); }
                catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { }
            }
            if (cover is not null) art.Children.Add(new Image { Stretch = Stretch.UniformToFill, Source = cover });
        }
        host.Children.Add(art);

        if (animate) ProfileTileAnimator.Attach(host, art, ProfileTileAnimator.Parse(card.Animation), accentColor);
        return host;
    }

    private static FrameworkElement CreateDetails(GrevDadFriend friend, GrevDadPublicCard card, FrameworkElement resources, bool isSelf, bool isBestFriend)
    {
        var avatar = new Border
        {
            Width = 46,
            Height = 46,
            Background = new SolidColorBrush(Color.FromRgb(31, 40, 58)),
            BorderBrush = new SolidColorBrush(PresenceColor(friend.Presence.Availability)),
            BorderThickness = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = CreateAvatarContent(friend, card)
        };
        ProfileAvatarShapeStyle.Apply(avatar, card.AvatarShape, 46);
        DockPanel.SetDock(avatar, Dock.Left);

        var lines = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
        lines.Children.Add(new TextBlock
        {
            Text = isBestFriend ? $"★ {friend.DisplayName}" : friend.DisplayName,
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var subline = new List<string>();
        if (card.ShowUsername && !string.IsNullOrWhiteSpace(friend.Username)) subline.Add($"@{friend.Username}");
        if (card.ShowLevel) subline.Add($"Level {friend.Level}");
        if (card.ShowXp) subline.Add($"{friend.TotalXp:N0} XP");
        // Real friends get account-wide totals from grev.dad; your own preview would show a
        // misleading local zero, so it leaves them out.
        var totals = new List<string>();
        if (!isSelf && card.ShowPlaytime) totals.Add(FormatDurationCompact(card.TotalTrackedSeconds));
        if (!isSelf && card.ShowSessions) totals.Add($"{card.CompletedSessions:N0} sessions");
        foreach (var line in new[] { subline, totals }.Where(parts => parts.Count > 0))
        {
            lines.Children.Add(new TextBlock
            {
                Text = string.Join("  •  ", line),
                FontSize = 11,
                Foreground = Brushes.White,
                Opacity = 0.8,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var status = StatusLine(friend, card, isSelf);
        if (status is not null)
        {
            lines.Children.Add(new TextBlock
            {
                Text = status,
                Margin = new Thickness(0, 2, 0, 0),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = friend.Presence.Availability == "offline"
                    ? (Brush)resources.FindResource("MutedBrush")
                    : (Brush)resources.FindResource("AccentBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        return new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(12, 0, 12, 10),
            VerticalAlignment = VerticalAlignment.Bottom,
            Children = { avatar, lines }
        };
    }

    /// <summary>What the tile's last line says: what they are playing, else their headline or
    /// status, else whether they are online.</summary>
    private static string? StatusLine(GrevDadFriend friend, GrevDadPublicCard card, bool isSelf)
    {
        if (!card.ShowStatus) return string.IsNullOrWhiteSpace(card.Headline) ? null : card.Headline;
        if (!isSelf && !string.IsNullOrWhiteSpace(friend.Presence.ActivityText))
        {
            return friend.Presence.ActivityType == "playing"
                ? $"🎮 {friend.Presence.ActivityText}"
                : friend.Presence.ActivityText;
        }
        if (!string.IsNullOrWhiteSpace(card.Headline)) return card.Headline;
        if (!string.IsNullOrWhiteSpace(card.StatusMessage)) return card.StatusMessage;
        return isSelf ? null : friend.Presence.Availability switch
        {
            "online" => "Online",
            "away" => "Away",
            "busy" => "Busy",
            _ => "Offline"
        };
    }

    private static FrameworkElement CreateCornerChip(GrevDadFriend friend, bool isSelf, FrameworkElement resources)
    {
        if (!isSelf)
        {
            var corner = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(12, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            corner.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 12,
                Height = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(PresenceColor(friend.Presence.Availability))
            });
            if (friend.IsVerified)
            {
                corner.Children.Add(new Border
                {
                    Margin = new Thickness(8, 0, 0, 0),
                    Padding = new Thickness(6, 1, 6, 1),
                    Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)),
                    Child = new TextBlock
                    {
                        Text = "✓ VERIFIED",
                        FontSize = 9,
                        FontWeight = FontWeights.Bold,
                        Foreground = (Brush)resources.FindResource("AccentBrush")
                    }
                });
            }
            return corner;
        }

        return new Border
        {
            Margin = new Thickness(10, 10, 0, 0),
            Padding = new Thickness(7, 2, 7, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "YOU",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)resources.FindResource("AccentBrush")
            }
        };
    }

    private static string FormatDurationCompact(long seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (span.TotalHours >= 100) return $"{Math.Floor(span.TotalHours):N0}h played";
        if (span.TotalHours >= 1) return $"{Math.Floor(span.TotalHours):N0}h {span.Minutes}m played";
        return $"{Math.Max(0, span.Minutes):N0}m played";
    }

    private static Color PresenceColor(string? availability) => availability switch
    {
        "online" => Color.FromRgb(0x39, 0xD9, 0x8A),
        "away" => Color.FromRgb(0xF5, 0xB8, 0x3D),
        "busy" => Color.FromRgb(0xEF, 0x5B, 0x5B),
        _ => Color.FromRgb(0x66, 0x71, 0x81)
    };

    private static Grid CreateAvatarContent(GrevDadFriend friend, GrevDadPublicCard card)
    {
        var grid = new Grid();
        var image = ProfileAvatarShapeStyle.TryLoadDataUrl(card.AvatarMedia);
        if (image is not null) grid.Children.Add(new Image { Source = image, Stretch = Stretch.UniformToFill });
        else grid.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(friend.DisplayName) ? "?" : friend.DisplayName[..1].ToUpperInvariant(),
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return grid;
    }
}

/// <summary>
/// The pre-made profile tile animations. Each is one or two cheap layers (brush offsets and
/// opacity, no blur) capped at 30 frames a second, started when the tile is shown and stopped when
/// it leaves the screen, so a full friends list stays light on the GPU.
/// </summary>
public static class ProfileTileAnimator
{
    private const int FrameRate = 30;

    public static IReadOnlyList<(ProfileTileAnimation Animation, string Name, string Description)> Choices { get; } =
    [
        (ProfileTileAnimation.None, "None", "Still"),
        (ProfileTileAnimation.Shimmer, "Shimmer", "A light sweeps across"),
        (ProfileTileAnimation.Pulse, "Pulse", "A soft glow breathes"),
        (ProfileTileAnimation.Heartbeat, "Heartbeat", "Beats like the intro"),
        (ProfileTileAnimation.Aurora, "Aurora", "Colours drift through"),
        (ProfileTileAnimation.Drift, "Drift", "The art slowly pans"),
        (ProfileTileAnimation.Sparkle, "Sparkle", "Twinkling stars"),
        (ProfileTileAnimation.Lightning, "Lightning", "Bolts crack and the tile flashes"),
        (ProfileTileAnimation.Glitch, "Glitch", "The art tears and jitters"),
        (ProfileTileAnimation.Embers, "Embers", "Fire sparks rise from below"),
        (ProfileTileAnimation.Rainbow, "Rainbow", "A full colour wave rolls through"),
        (ProfileTileAnimation.Rays, "God Rays", "Light beams spin behind you"),
        (ProfileTileAnimation.Snow, "Blizzard", "Heavy snow blows across"),
        (ProfileTileAnimation.Matrix, "Code Rain", "Green code pours down"),
        (ProfileTileAnimation.NeonEdge, "Neon Edge", "Light races round the border"),
        (ProfileTileAnimation.BassThump, "Bass Drop", "The art thumps to a beat"),
        (ProfileTileAnimation.Confetti, "Confetti", "A party of falling colour")
    ];

    public static ProfileTileAnimation Parse(string? value) =>
        Enum.TryParse<ProfileTileAnimation>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : ProfileTileAnimation.None;

    public static string ToWire(ProfileTileAnimation animation) => animation.ToString().ToLowerInvariant();

    /// <summary>Adds the animation to <paramref name="host"/>; <paramref name="art"/> is the layer
    /// Drift moves.</summary>
    public static void Attach(Grid host, FrameworkElement art, ProfileTileAnimation animation, Color accent)
    {
        var starts = new List<Action>();
        var stops = new List<Action>();

        void Run(Animatable target, DependencyProperty property, AnimationTimeline timeline)
        {
            Timeline.SetDesiredFrameRate(timeline, FrameRate);
            starts.Add(() => target.BeginAnimation(property, timeline));
            stops.Add(() => target.BeginAnimation(property, null));
        }
        void RunOn(UIElement target, DependencyProperty property, AnimationTimeline timeline)
        {
            Timeline.SetDesiredFrameRate(timeline, FrameRate);
            starts.Add(() => target.BeginAnimation(property, timeline));
            stops.Add(() => target.BeginAnimation(property, null));
        }

        switch (animation)
        {
            case ProfileTileAnimation.Shimmer:
            {
                var shift = new TranslateTransform(-1.2, 0);
                var brush = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    RelativeTransform = shift,
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.35),
                        new GradientStop(Color.FromArgb(70, 255, 255, 255), 0.5),
                        new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65)
                    }
                };
                host.Children.Add(Layer(brush));
                var sweep = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(4.5) };
                sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(-1.2, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(-1.2, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.6))));
                sweep.KeyFrames.Add(new EasingDoubleKeyFrame(1.2, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.1)), new SineEase { EasingMode = EasingMode.EaseInOut }));
                sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.2, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.5))));
                Run(shift, TranslateTransform.XProperty, sweep);
                break;
            }
            case ProfileTileAnimation.Pulse:
            case ProfileTileAnimation.Heartbeat:
            {
                var glow = Layer(new RadialGradientBrush(Color.FromArgb(150, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B))
                {
                    RadiusX = 0.75,
                    RadiusY = 0.9,
                    Center = new Point(0.25, 0.85),
                    GradientOrigin = new Point(0.25, 0.85)
                });
                glow.Opacity = 0.15;
                host.Children.Add(glow);
                AnimationTimeline beat;
                if (animation == ProfileTileAnimation.Pulse)
                {
                    beat = new DoubleAnimation(0.12, 0.75, TimeSpan.FromSeconds(1.5))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                }
                else
                {
                    // Lub-dub, then rest.
                    var frames = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(1.15) };
                    foreach (var (time, value) in new[] { (0.0, 0.1), (0.1, 0.9), (0.26, 0.25), (0.36, 0.7), (0.62, 0.1), (1.15, 0.1) })
                        frames.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time)), new QuadraticEase()));
                    beat = frames;
                }
                RunOn(glow, UIElement.OpacityProperty, beat);
                break;
            }
            case ProfileTileAnimation.Aurora:
            {
                var first = new RadialGradientBrush(Color.FromArgb(120, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B))
                {
                    RadiusX = 0.6, RadiusY = 0.9, Center = new Point(0.1, 0.3), GradientOrigin = new Point(0.1, 0.3)
                };
                var second = new RadialGradientBrush(Color.FromArgb(110, 0x3C, 0xD6, 0xB4), Color.FromArgb(0, 0x3C, 0xD6, 0xB4))
                {
                    RadiusX = 0.55, RadiusY = 0.85, Center = new Point(0.9, 0.7), GradientOrigin = new Point(0.9, 0.7)
                };
                host.Children.Add(Layer(first));
                host.Children.Add(Layer(second));
                foreach (var (brush, from, to, seconds) in new[]
                         {
                             (first, new Point(0.1, 0.3), new Point(0.85, 0.5), 7.0),
                             (second, new Point(0.9, 0.7), new Point(0.2, 0.4), 9.0)
                         })
                {
                    PointAnimation Move() => new(from, to, TimeSpan.FromSeconds(seconds))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Run(brush, RadialGradientBrush.CenterProperty, Move());
                    Run(brush, RadialGradientBrush.GradientOriginProperty, Move());
                }
                break;
            }
            case ProfileTileAnimation.Drift:
            {
                var scale = new ScaleTransform(1.04, 1.04);
                var move = new TranslateTransform();
                art.RenderTransform = new TransformGroup { Children = { scale, move } };
                DoubleAnimation Slow(double from, double to) => new(from, to, TimeSpan.FromSeconds(11))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Run(scale, ScaleTransform.ScaleXProperty, Slow(1.04, 1.16));
                Run(scale, ScaleTransform.ScaleYProperty, Slow(1.04, 1.16));
                Run(move, TranslateTransform.XProperty, Slow(-8, 8));
                break;
            }
            case ProfileTileAnimation.Sparkle:
            {
                var group = new DrawingGroup();
                // A fixed scatter (the same on every tile) in a 200 × 100 space.
                var spots = new[] { (22, 18, 0.0), (64, 40, 0.7), (118, 14, 1.3), (160, 34, 0.35), (184, 70, 1.7), (92, 64, 1.0), (40, 80, 2.0), (140, 86, 0.55) };
                group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 200, 100))));
                foreach (var (x, y, delay) in spots)
                {
                    var star = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)) { Opacity = 0 };
                    group.Children.Add(new GeometryDrawing(star, null, new EllipseGeometry(new Point(x, y), 1.6, 1.6)));
                    var twinkle = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(2.4), BeginTime = TimeSpan.FromSeconds(delay) };
                    twinkle.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    twinkle.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.35)), new QuadraticEase()));
                    twinkle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.1)), new QuadraticEase()));
                    twinkle.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.4))));
                    Run(star, Brush.OpacityProperty, twinkle);
                }
                host.Children.Add(Layer(new DrawingBrush(group) { Stretch = Stretch.UniformToFill }));
                break;
            }
            case ProfileTileAnimation.Lightning:
            {
                var flash = Layer(new SolidColorBrush(Color.FromArgb(200, 225, 235, 255)));
                flash.Opacity = 0;
                host.Children.Add(flash);
                RunOn(flash, UIElement.OpacityProperty, Frames(3.6, (0, 0), (0.04, 1), (0.1, 0.1), (0.16, 0.85), (0.4, 0), (3.6, 0)));
                var bolt = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M0.62,0 L0.52,0.32 L0.6,0.34 L0.46,0.7 L0.54,0.71 L0.4,1"),
                    Stroke = Brushes.White,
                    StrokeThickness = 3,
                    Stretch = Stretch.Fill,
                    Opacity = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Width = 46,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = accent, BlurRadius = 18, ShadowDepth = 0 }
                };
                host.Children.Add(bolt);
                RunOn(bolt, UIElement.OpacityProperty, Frames(3.6, (0, 0), (0.04, 1), (0.3, 0.9), (0.42, 0), (3.6, 0)));
                break;
            }
            case ProfileTileAnimation.Glitch:
            {
                var jitter = new TranslateTransform();
                art.RenderTransform = jitter;
                RunOn(art, UIElement.OpacityProperty, Frames(2.2, (0, 1), (1.5, 1), (1.52, 0.55), (1.56, 1), (1.62, 0.7), (1.66, 1), (2.2, 1)));
                Run(jitter, TranslateTransform.XProperty, Frames(2.2, (0, 0), (1.5, 0), (1.52, -9), (1.55, 7), (1.6, -4), (1.64, 10), (1.68, 0), (2.2, 0)));
                foreach (var (colour, top, delay) in new[] { (Color.FromArgb(150, 255, 0, 90), 0.3, 1.52), (Color.FromArgb(150, 0, 230, 255), 0.62, 1.58) })
                {
                    var bar = new System.Windows.Shapes.Rectangle { Fill = new SolidColorBrush(colour), Height = 7, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false };
                    host.Children.Add(bar);
                    host.SizeChanged += (_, size) => bar.Margin = new Thickness(0, size.NewSize.Height * top, 0, 0);
                    RunOn(bar, UIElement.OpacityProperty, Frames(2.2, (0, 0), (delay, 0), (delay + 0.02, 1), (delay + 0.1, 0), (2.2, 0)));
                }
                break;
            }
            case ProfileTileAnimation.Embers:
            case ProfileTileAnimation.Snow:
            case ProfileTileAnimation.Confetti:
            case ProfileTileAnimation.Matrix:
            {
                host.Children.Add(Particles(animation, accent, Run));
                if (animation == ProfileTileAnimation.Embers)
                {
                    var heat = Layer(new LinearGradientBrush(Color.FromArgb(0, 255, 90, 20), Color.FromArgb(130, 255, 90, 20), 90));
                    host.Children.Add(heat);
                    RunOn(heat, UIElement.OpacityProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromSeconds(0.9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
                }
                break;
            }
            case ProfileTileAnimation.Rainbow:
            {
                var shift = new TranslateTransform(0, 0);
                var brush = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0.4),
                    SpreadMethod = GradientSpreadMethod.Repeat,
                    RelativeTransform = shift
                };
                var hues = new[] { Color.FromArgb(95, 255, 40, 80), Color.FromArgb(95, 255, 170, 30), Color.FromArgb(95, 250, 240, 60), Color.FromArgb(95, 60, 230, 120), Color.FromArgb(95, 40, 160, 255), Color.FromArgb(95, 170, 80, 255), Color.FromArgb(95, 255, 40, 80) };
                for (var index = 0; index < hues.Length; index++) brush.GradientStops.Add(new GradientStop(hues[index], index / (double)(hues.Length - 1)));
                host.Children.Add(Layer(brush));
                Run(shift, TranslateTransform.XProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever });
                break;
            }
            case ProfileTileAnimation.Rays:
            {
                var beams = new DrawingGroup();
                for (var beam = 0; beam < 12; beam++)
                {
                    var angle = beam * Math.PI / 6;
                    var next = angle + Math.PI / 18;
                    beams.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(70, accent.R, accent.G, accent.B)), null,
                        new PathGeometry([new PathFigure(new Point(0, 0), [new LineSegment(new Point(Math.Cos(angle) * 100, Math.Sin(angle) * 100), false), new LineSegment(new Point(Math.Cos(next) * 100, Math.Sin(next) * 100), false)], true)])));
                }
                var spin = new RotateTransform();
                var rays = new System.Windows.Shapes.Rectangle
                {
                    Width = 900,
                    Height = 900,
                    Fill = new DrawingBrush(beams) { Stretch = Stretch.Uniform },
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = spin,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                host.Children.Add(new Grid { ClipToBounds = true, IsHitTestVisible = false, Children = { new Viewbox { Stretch = Stretch.UniformToFill, Child = new Grid { Width = 600, Height = 300, Children = { rays } } } } });
                Run(spin, RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(14)) { RepeatBehavior = RepeatBehavior.Forever });
                break;
            }
            case ProfileTileAnimation.NeonEdge:
            {
                var turn = new RotateTransform(0, 0.5, 0.5);
                var edge = new System.Windows.Shapes.Rectangle
                {
                    StrokeThickness = 4,
                    IsHitTestVisible = false,
                    Stroke = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 1),
                        RelativeTransform = turn,
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.2),
                            new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.5),
                            new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.8)
                        }
                    },
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = accent, BlurRadius = 12, ShadowDepth = 0 }
                };
                host.Children.Add(edge);
                Run(turn, RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(2)) { RepeatBehavior = RepeatBehavior.Forever });
                break;
            }
            case ProfileTileAnimation.BassThump:
            {
                var scale = new ScaleTransform(1, 1);
                art.RenderTransform = scale;
                var thump = Frames(0.75, (0, 1.0), (0.06, 1.09), (0.3, 1.0), (0.75, 1.0));
                Run(scale, ScaleTransform.ScaleXProperty, thump);
                Run(scale, ScaleTransform.ScaleYProperty, thump.Clone());
                var pump = Layer(new RadialGradientBrush(Color.FromArgb(120, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B)));
                host.Children.Add(pump);
                RunOn(pump, UIElement.OpacityProperty, Frames(0.75, (0, 0.1), (0.06, 1), (0.4, 0.1), (0.75, 0.1)));
                break;
            }
        }

        if (starts.Count == 0) return;
        host.Loaded += (_, _) => starts.ForEach(start => start());
        host.Unloaded += (_, _) => stops.ForEach(stop => stop());
    }

    private static System.Windows.Shapes.Rectangle Layer(Brush fill) =>
        new() { Fill = fill, IsHitTestVisible = false };

    private static DoubleAnimationUsingKeyFrames Frames(double seconds, params (double Time, double Value)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(seconds) };
        foreach (var (time, value) in frames)
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time))));
        return animation;
    }

    /// <summary>Falling or rising particles drawn in a 200 × 100 space scaled over the tile.</summary>
    private static FrameworkElement Particles(ProfileTileAnimation animation, Color accent, Action<Animatable, DependencyProperty, AnimationTimeline> run)
    {
        var canvas = new Canvas { Width = 200, Height = 100, ClipToBounds = true };
        var random = new Random(11);
        var confetti = new[] { Color.FromRgb(255, 77, 109), Color.FromRgb(255, 200, 61), Color.FromRgb(60, 224, 138), Color.FromRgb(61, 200, 255), Color.FromRgb(168, 107, 255), accent };
        var count = animation switch { ProfileTileAnimation.Snow => 60, ProfileTileAnimation.Matrix => 22, _ => 34 };
        for (var index = 0; index < count; index++)
        {
            UIElement piece;
            var x = random.NextDouble() * 200;
            switch (animation)
            {
                case ProfileTileAnimation.Embers:
                    piece = new System.Windows.Shapes.Ellipse { Width = 1.6, Height = 1.6, Fill = new SolidColorBrush(Color.FromRgb(255, (byte)random.Next(120, 220), 40)) };
                    break;
                case ProfileTileAnimation.Snow:
                    var size = 0.8 + random.NextDouble() * 1.8;
                    piece = new System.Windows.Shapes.Ellipse { Width = size, Height = size, Fill = Brushes.White, Opacity = 0.85 };
                    break;
                case ProfileTileAnimation.Matrix:
                    piece = new TextBlock
                    {
                        Text = string.Concat(Enumerable.Range(0, 8).Select(_ => (char)random.Next(0x30A0, 0x30FF))),
                        FontSize = 5,
                        LineHeight = 5.5,
                        Width = 6,
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = new FontFamily("Consolas"),
                        Foreground = new LinearGradientBrush(Color.FromArgb(0, 80, 255, 120), Color.FromArgb(255, 150, 255, 170), 90)
                    };
                    break;
                default:
                    piece = new System.Windows.Shapes.Rectangle { Width = 2.4, Height = 1.4, Fill = new SolidColorBrush(confetti[index % confetti.Length]) };
                    break;
            }
            Canvas.SetLeft(piece, x);
            var move = new TranslateTransform();
            var spin = new RotateTransform(animation == ProfileTileAnimation.Confetti ? random.Next(360) : 0);
            piece.RenderTransform = new TransformGroup { Children = { spin, move } };
            canvas.Children.Add(piece);
            var seconds = animation switch
            {
                ProfileTileAnimation.Snow => 1.6 + random.NextDouble() * 1.4,
                ProfileTileAnimation.Matrix => 1.2 + random.NextDouble() * 1.6,
                ProfileTileAnimation.Embers => 1.8 + random.NextDouble() * 1.6,
                _ => 2.2 + random.NextDouble() * 1.8
            };
            var begin = TimeSpan.FromSeconds(random.NextDouble() * 3);
            var (from, to) = animation == ProfileTileAnimation.Embers ? (105.0, -8.0) : (-50.0, 108.0);
            if (animation is ProfileTileAnimation.Snow or ProfileTileAnimation.Confetti or ProfileTileAnimation.Embers) from = animation == ProfileTileAnimation.Embers ? 105 : -6;
            var fall = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
            Timeline.SetDesiredFrameRate(fall, 30);
            run(move, TranslateTransform.YProperty, fall);
            if (animation is ProfileTileAnimation.Snow or ProfileTileAnimation.Embers or ProfileTileAnimation.Confetti)
            {
                var drift = animation == ProfileTileAnimation.Snow ? -26.0 : 6.0;
                var sideways = new DoubleAnimation(0, drift, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
                Timeline.SetDesiredFrameRate(sideways, 30);
                run(move, TranslateTransform.XProperty, sideways);
            }
            if (animation == ProfileTileAnimation.Confetti)
            {
                var tumble = new DoubleAnimation(0, 720, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
                Timeline.SetDesiredFrameRate(tumble, 30);
                run(spin, RotateTransform.AngleProperty, tumble);
            }
        }
        return new Viewbox { Stretch = Stretch.UniformToFill, Child = canvas, IsHitTestVisible = false };
    }
}

/// <summary>
/// Plays an animated GIF in an Image. WPF shows only a GIF's first frame, so the frames are
/// composed once (honouring each frame's position and disposal) into a small, capped set of frozen
/// bitmaps and stepped by an animation at the GIF's own timing.
/// </summary>
public sealed class GifAnimation
{
    private const int MaxWidth = 560;
    private const long PixelBudget = 6_000_000; // about 24 MB of frames per GIF
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, GifAnimation> Cache = new();

    private GifAnimation(IReadOnlyList<BitmapSource> frames, IReadOnlyList<TimeSpan> delays)
    {
        Frames = frames;
        Delays = delays;
    }

    public IReadOnlyList<BitmapSource> Frames { get; }
    public IReadOnlyList<TimeSpan> Delays { get; }

    /// <summary>An animated GIF from the local file, else from a data URL. Null when neither is an
    /// animated GIF (a still picture is shown the ordinary way).</summary>
    public static GifAnimation? TryLoad(string? localFile, string? dataUrl)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(localFile) && localFile.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) && File.Exists(localFile))
            {
                var info = new FileInfo(localFile);
                if (info.Length > 15 * 1024 * 1024) return null;
                var key = $"{info.FullName}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
                return Cached(key, () => File.ReadAllBytes(localFile));
            }
            if (!string.IsNullOrWhiteSpace(dataUrl) && dataUrl.StartsWith("data:image/gif;base64,", StringComparison.OrdinalIgnoreCase) && dataUrl.Length < 2_000_000)
            {
                return Cached($"data|{dataUrl.Length}|{dataUrl.GetHashCode()}", () => Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
        }
        return null;
    }

    public void Attach(Image image)
    {
        if (Frames.Count < 2) return;
        var steps = new ObjectAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        var at = TimeSpan.Zero;
        for (var index = 0; index < Frames.Count; index++)
        {
            steps.KeyFrames.Add(new DiscreteObjectKeyFrame(Frames[index], KeyTime.FromTimeSpan(at)));
            at += Delays[index];
        }
        steps.Duration = at;
        image.Loaded += (_, _) => image.BeginAnimation(Image.SourceProperty, steps);
        image.Unloaded += (_, _) => image.BeginAnimation(Image.SourceProperty, null);
    }

    private static GifAnimation? Cached(string key, Func<byte[]> read)
    {
        lock (CacheGate) if (Cache.TryGetValue(key, out var hit)) return hit;
        var decoded = Decode(read());
        if (decoded is null) return null;
        lock (CacheGate)
        {
            if (Cache.Count >= 6) Cache.Remove(Cache.Keys.First());
            Cache[key] = decoded;
        }
        return decoded;
    }

    public static GifAnimation? Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count < 2) return null;

        var width = ReadUShort(decoder.Metadata, "/logscrdesc/Width") ?? decoder.Frames[0].PixelWidth;
        var height = ReadUShort(decoder.Metadata, "/logscrdesc/Height") ?? decoder.Frames[0].PixelHeight;
        if (width <= 0 || height <= 0) return null;
        var scale = Math.Min(1.0, MaxWidth / (double)width);
        var outWidth = Math.Max(1, (int)Math.Round(width * scale));
        var outHeight = Math.Max(1, (int)Math.Round(height * scale));
        // Long GIFs keep every n-th frame (and add up the skipped frames' time) to stay in budget.
        var maxFrames = (int)Math.Clamp(PixelBudget / ((long)outWidth * outHeight), 2, 240);
        var stride = (int)Math.Ceiling(decoder.Frames.Count / (double)maxFrames);

        var frames = new List<BitmapSource>();
        var delays = new List<TimeSpan>();
        var canvas = new RenderTargetBitmap(outWidth, outHeight, 96, 96, PixelFormats.Pbgra32);
        BitmapSource? restore = null;
        var pending = TimeSpan.Zero;
        for (var index = 0; index < decoder.Frames.Count; index++)
        {
            var frame = decoder.Frames[index];
            var metadata = frame.Metadata as BitmapMetadata;
            var left = (ReadUShort(metadata, "/imgdesc/Left") ?? 0) * scale;
            var top = (ReadUShort(metadata, "/imgdesc/Top") ?? 0) * scale;
            var rect = new Rect(left, top, frame.PixelWidth * scale, frame.PixelHeight * scale);
            var delay = (ReadUShort(metadata, "/grctlext/Delay") ?? 10) * 10;
            var disposal = ReadByte(metadata, "/grctlext/Disposal") ?? 0;

            var before = disposal == 3 ? Snapshot(canvas) : null;
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen()) context.DrawImage(frame, rect);
            canvas.Render(visual);

            pending += TimeSpan.FromMilliseconds(delay < 20 ? 100 : delay);
            if (index % stride == 0 || index == decoder.Frames.Count - 1)
            {
                frames.Add(Snapshot(canvas));
                delays.Add(pending);
                pending = TimeSpan.Zero;
            }

            if (disposal == 2)
            {
                // Restore to background: clear this frame's area.
                var cleared = new RenderTargetBitmap(outWidth, outHeight, 96, 96, PixelFormats.Pbgra32);
                var redraw = new DrawingVisual();
                using (var context = redraw.RenderOpen())
                {
                    context.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, outWidth, outHeight)), new RectangleGeometry(rect)));
                    context.DrawImage(Snapshot(canvas), new Rect(0, 0, outWidth, outHeight));
                    context.Pop();
                }
                cleared.Render(redraw);
                canvas = cleared;
            }
            else if (disposal == 3 && (restore = before) is not null)
            {
                var previous = new RenderTargetBitmap(outWidth, outHeight, 96, 96, PixelFormats.Pbgra32);
                var redraw = new DrawingVisual();
                using (var context = redraw.RenderOpen()) context.DrawImage(restore, new Rect(0, 0, outWidth, outHeight));
                previous.Render(redraw);
                canvas = previous;
            }
        }
        if (frames.Count < 2) return null;
        if (pending > TimeSpan.Zero) delays[^1] += pending;
        return new GifAnimation(frames, delays);
    }

    private static BitmapSource Snapshot(RenderTargetBitmap canvas)
    {
        var copy = new WriteableBitmap(canvas);
        copy.Freeze();
        return copy;
    }

    private static int? ReadUShort(BitmapMetadata? metadata, string query)
    {
        try { return metadata?.GetQuery(query) is ushort value ? value : null; }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static int? ReadByte(BitmapMetadata? metadata, string query)
    {
        try { return metadata?.GetQuery(query) is byte value ? value : null; }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
    }
}

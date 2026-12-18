using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Grevstation.Presentation;

/// <summary>
/// Glides scroll views to a newly focused button instead of snapping. WPF scrolls a focused
/// element into view instantly, so moving along a carousel or down a settings page jumps a
/// whole step at a time. While enabled, a button's request to be brought into view is taken over
/// before any scroll view handles it: every pixel-scrolling ancestor is eased to the same offset
/// WPF would have chosen. Mouse-wheel scrolling cancels a glide in progress.
/// </summary>
public static class ShellSmoothScroll
{
    private sealed class Glide
    {
        public double FromX, FromY, ToX, ToY;
        public TimeSpan Started;
        public TimeSpan Duration;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Glides = new();
    private static readonly List<WeakReference<ScrollViewer>> Active = [];
    private static bool _registered;
    private static bool _ticking;

    /// <summary>Off by default so views used on their own (tests, previews) scroll as WPF does.</summary>
    public static bool Enabled { get; set; }

    /// <summary>Glide length at normal animation speed.</summary>
    public static double DurationMilliseconds { get; set; } = 170;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(ButtonBase), FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler(OnRequestBringIntoView));
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler((sender, _) => Stop((ScrollViewer)sender)), handledEventsToo: true);
    }

    private static void OnRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Only act where the request starts, on the button itself; scroll views further up the
        // route are handled here in one pass.
        if (!Enabled || e.Handled || !ReferenceEquals(sender, e.OriginalSource) || sender is not FrameworkElement element) return;
        if (!element.IsLoaded || element.ActualWidth <= 0 || element.ActualHeight <= 0) return;

        var viewers = new List<ScrollViewer>();
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not ScrollViewer viewer) continue;
            // Item-based scrolling counts in items, not pixels; leave those to WPF entirely.
            if (viewer.CanContentScroll) return;
            viewers.Add(viewer);
        }
        if (viewers.Count == 0) return;

        var target = e.TargetRect.IsEmpty ? new Rect(0, 0, element.ActualWidth, element.ActualHeight) : e.TargetRect;
        // An inner glide moves the element before an outer view's turn, so later views account
        // for it.
        double pendingX = 0, pendingY = 0;
        var handled = false;
        foreach (var viewer in viewers)
        {
            var viewport = GetViewport(viewer);
            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(viewport).TransformBounds(target);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            bounds.Offset(-pendingX, -pendingY);

            var currentX = CurrentTarget(viewer, horizontal: true);
            var currentY = CurrentTarget(viewer, horizontal: false);
            var toX = Clamp(currentX + Needed(bounds.Left, bounds.Right, viewer.ViewportWidth), viewer.ScrollableWidth);
            var toY = Clamp(currentY + Needed(bounds.Top, bounds.Bottom, viewer.ViewportHeight), viewer.ScrollableHeight);
            if (viewer.ScrollableWidth <= 0) toX = viewer.HorizontalOffset;
            if (viewer.ScrollableHeight <= 0) toY = viewer.VerticalOffset;
            pendingX += toX - currentX;
            pendingY += toY - currentY;
            if (Math.Abs(toX - viewer.HorizontalOffset) > 0.5 || Math.Abs(toY - viewer.VerticalOffset) > 0.5)
                Start(viewer, toX, toY);
            handled = true;
        }
        e.Handled = handled;
    }

    /// <summary>How far to scroll so [start, end] fits a viewport of the given size: the
    /// smallest move, aligning to the start when the item is bigger than the viewport.</summary>
    private static double Needed(double start, double end, double size)
    {
        if (size <= 0) return 0;
        if (start < 0) return start;
        if (end > size) return Math.Min(start, end - size);
        return 0;
    }

    private static double Clamp(double value, double max) => Math.Max(0, Math.Min(max, value));

    private static FrameworkElement GetViewport(ScrollViewer viewer) =>
        viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) as FrameworkElement ?? viewer;

    private static double CurrentTarget(ScrollViewer viewer, bool horizontal) =>
        Glides.TryGetValue(viewer, out var glide) && IsGliding(viewer)
            ? horizontal ? glide.ToX : glide.ToY
            : horizontal ? viewer.HorizontalOffset : viewer.VerticalOffset;

    private static bool IsGliding(ScrollViewer viewer) =>
        Active.Any(reference => reference.TryGetTarget(out var active) && ReferenceEquals(active, viewer));

    private static void Start(ScrollViewer viewer, double toX, double toY)
    {
        var glide = Glides.GetOrCreateValue(viewer);
        glide.FromX = viewer.HorizontalOffset;
        glide.FromY = viewer.VerticalOffset;
        glide.ToX = toX;
        glide.ToY = toY;
        glide.Started = Now;
        glide.Duration = TimeSpan.FromMilliseconds(Math.Max(1, DurationMilliseconds));
        if (!IsGliding(viewer)) Active.Add(new WeakReference<ScrollViewer>(viewer));
        if (!_ticking)
        {
            _ticking = true;
            CompositionTarget.Rendering += Tick;
        }
    }

    /// <summary>Ends a glide where it is (the player took over with the mouse wheel).</summary>
    public static void Stop(ScrollViewer viewer) =>
        Active.RemoveAll(reference => !reference.TryGetTarget(out var active) || ReferenceEquals(active, viewer));

    private static TimeSpan Now => TimeSpan.FromTicks(Environment.TickCount64 * TimeSpan.TicksPerMillisecond);

    private static void Tick(object? sender, EventArgs e)
    {
        var now = Now;
        foreach (var reference in Active.ToArray())
        {
            if (!reference.TryGetTarget(out var viewer) || !Glides.TryGetValue(viewer, out var glide) || !viewer.IsLoaded)
            {
                Active.Remove(reference);
                continue;
            }
            var progress = Math.Clamp((now - glide.Started).TotalMilliseconds / glide.Duration.TotalMilliseconds, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            viewer.ScrollToHorizontalOffset(glide.FromX + (glide.ToX - glide.FromX) * eased);
            viewer.ScrollToVerticalOffset(glide.FromY + (glide.ToY - glide.FromY) * eased);
            if (progress >= 1) Active.Remove(reference);
        }
        if (Active.Count == 0)
        {
            CompositionTarget.Rendering -= Tick;
            _ticking = false;
        }
    }
}

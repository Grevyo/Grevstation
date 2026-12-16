namespace Grevstation.SystemServices;

/// <summary>
/// Decides whether Grevstation restarts itself after a fatal error. A controller-only player
/// must not be left on the Windows desktop by one bad moment, but a fault that recurs at start
/// must not turn into an endless crash loop either: after <see cref="MaximumRestarts"/> crashes
/// within <see cref="Window"/> it stops restarting and the crash log explains why.
/// </summary>
public static class CrashRestartPolicy
{
    public const int MaximumRestarts = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public static (bool Restart, IReadOnlyList<DateTimeOffset> History) Decide(IEnumerable<DateTimeOffset> previousCrashes, DateTimeOffset now)
    {
        var recent = previousCrashes.Where(time => time > now - Window && time <= now).OrderBy(time => time).ToList();
        recent.Add(now);
        return (recent.Count <= MaximumRestarts, recent);
    }
}

using Grevstation.Runtime;

namespace Grevstation.Profiles;

public sealed record ProfileTopAppStat(
    string AppId,
    string AppName,
    long TotalSeconds,
    int SessionCount,
    bool IsRunning,
    DateTimeOffset LastActivityAtUtc);

public sealed record ProfileRecentActivityStat(
    string AppId,
    string AppName,
    long TotalSeconds,
    int SessionCount,
    bool IsRunning,
    DateTimeOffset LastActivityAtUtc);

public sealed record ProfileMilestoneStat(
    string MilestoneId,
    string Title,
    string Description,
    bool IsEarned,
    long ProgressValue,
    long TargetValue,
    string ProgressLabel);

public sealed record ProfileStatSourceSnapshot(
    string SourceId,
    string DisplayName,
    bool IsConnected,
    string Status,
    long TotalSeconds,
    int CompletedSessions,
    int ActiveSessions,
    int UniqueApps,
    DateTimeOffset? LastActivityAtUtc,
    IReadOnlyList<ProfileTopAppStat> TopApps,
    IReadOnlyList<ProfileRecentActivityStat> RecentActivity);

public sealed record ProfileLevelProgress(
    int Level,
    long TotalXp,
    long XpIntoLevel,
    long XpRequiredForNextLevel,
    double ProgressPercent);

public sealed record ProfileStatsSnapshot(
    ProfileLevelProgress Progression,
    long TotalTrackedSeconds,
    int CompletedSessions,
    int ActiveSessions,
    int UniqueApps,
    DateTimeOffset? LastActivityAtUtc,
    IReadOnlyList<ProfileTopAppStat> TopApps,
    IReadOnlyList<ProfileRecentActivityStat> RecentActivity,
    IReadOnlyList<ProfileMilestoneStat> Milestones,
    IReadOnlyList<ProfileStatSourceSnapshot> Sources);

public sealed record ProfileStatsContext(
    string GrevId,
    IReadOnlyList<LaunchSessionSnapshot> ActiveRuntimeSessions);

public interface IProfileStatsSource
{
    string SourceId { get; }
    string DisplayName { get; }
    Task<ProfileStatSourceSnapshot> ReadAsync(
        ProfileStatsContext context,
        CancellationToken cancellationToken = default);
}

public sealed class GrevstationProfileStatsSource : IProfileStatsSource
{
    private readonly PlaytimeService _playtime;

    public string SourceId => "grev-home";
    public string DisplayName => "Grevstation";

    public GrevstationProfileStatsSource(PlaytimeService playtime)
    {
        _playtime = playtime;
    }

    public async Task<ProfileStatSourceSnapshot> ReadAsync(
        ProfileStatsContext context,
        CancellationToken cancellationToken = default)
    {
        var stored = await _playtime.GetForGrevIdAsync(context.GrevId, cancellationToken);
        var active = context.ActiveRuntimeSessions
            .Where(session => session.Participants.Any(participant =>
                string.Equals(participant.GrevId, context.GrevId, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        var combined = stored.Apps.Values.ToDictionary(
            app => app.AppId,
            app => new MutableAppStat(
                app.AppId,
                app.AppName,
                app.TotalSeconds,
                app.SessionCount,
                false,
                app.LastPlayedAtUtc),
            StringComparer.OrdinalIgnoreCase);

        foreach (var session in active)
        {
            var liveSeconds = Math.Max(0L, (long)Math.Floor(session.Elapsed.TotalSeconds));
            if (combined.TryGetValue(session.AppId, out var app))
            {
                app.AppName = session.AppName;
                app.TotalSeconds += liveSeconds;
                app.IsRunning = true;
                app.LastActivityAtUtc = DateTimeOffset.UtcNow;
            }
            else
            {
                combined[session.AppId] = new MutableAppStat(
                    session.AppId,
                    session.AppName,
                    liveSeconds,
                    0,
                    true,
                    DateTimeOffset.UtcNow);
            }
        }

        var completedSeconds = stored.Apps.Values.Sum(app => app.TotalSeconds);
        var activeSeconds = active.Sum(session => Math.Max(0L, (long)Math.Floor(session.Elapsed.TotalSeconds)));
        var lastStored = stored.Apps.Count == 0
            ? (DateTimeOffset?)null
            : stored.Apps.Values.Max(app => app.LastPlayedAtUtc);
        var lastActive = active.Length == 0
            ? (DateTimeOffset?)null
            : DateTimeOffset.UtcNow;
        var lastActivity = Max(lastStored, lastActive);

        var topApps = combined.Values
            .OrderByDescending(app => app.TotalSeconds)
            .ThenBy(app => app.AppName, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .Select(app => new ProfileTopAppStat(
                app.AppId,
                app.AppName,
                app.TotalSeconds,
                app.SessionCount,
                app.IsRunning,
                app.LastActivityAtUtc))
            .ToArray();

        var recentActivity = combined.Values
            .OrderByDescending(app => app.LastActivityAtUtc)
            .ThenBy(app => app.AppName, StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .Select(app => new ProfileRecentActivityStat(
                app.AppId,
                app.AppName,
                app.TotalSeconds,
                app.SessionCount,
                app.IsRunning,
                app.LastActivityAtUtc))
            .ToArray();

        return new ProfileStatSourceSnapshot(
            SourceId,
            DisplayName,
            true,
            active.Length > 0
                ? $"Tracking {active.Length} running app{(active.Length == 1 ? string.Empty : "s")} now."
                : "Connected to Grevstation managed-app playtime.",
            completedSeconds + activeSeconds,
            stored.Apps.Values.Sum(app => app.SessionCount),
            active.Length,
            Math.Max(combined.Keys.Count(id=>id!="cloud-legacy-history"),stored.UniqueAppsFloor),
            lastActivity,
            topApps,
            recentActivity);
    }

    private static DateTimeOffset? Max(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (!left.HasValue) return right;
        if (!right.HasValue) return left;
        return left.Value >= right.Value ? left : right;
    }

    private sealed class MutableAppStat
    {
        public string AppId { get; }
        public string AppName { get; set; }
        public long TotalSeconds { get; set; }
        public int SessionCount { get; }
        public bool IsRunning { get; set; }
        public DateTimeOffset LastActivityAtUtc { get; set; }

        public MutableAppStat(
            string appId,
            string appName,
            long totalSeconds,
            int sessionCount,
            bool isRunning,
            DateTimeOffset lastActivityAtUtc)
        {
            AppId = appId;
            AppName = appName;
            TotalSeconds = totalSeconds;
            SessionCount = sessionCount;
            IsRunning = isRunning;
            LastActivityAtUtc = lastActivityAtUtc;
        }
    }
}

public sealed class ProfileStatsService
{
    private readonly IReadOnlyList<IProfileStatsSource> _sources;
    private readonly Grevstation.Storage.AppPaths _paths;

    public ProfileStatsService(IEnumerable<IProfileStatsSource> sources, Grevstation.Storage.AppPaths? paths = null)
    {
        _sources = sources.ToArray();
        _paths = paths ?? new Grevstation.Storage.AppPaths();
    }

    public async Task<ProfileStatsSnapshot> GetAsync(
        string grevId,
        IReadOnlyList<LaunchSessionSnapshot> activeRuntimeSessions,
        CancellationToken cancellationToken = default)
    {
        var context = new ProfileStatsContext(grevId, activeRuntimeSessions);
        var sources = new List<ProfileStatSourceSnapshot>();

        foreach (var source in _sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                sources.Add(await source.ReadAsync(context, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                sources.Add(new ProfileStatSourceSnapshot(
                    source.SourceId,
                    source.DisplayName,
                    false,
                    $"Unavailable: {ex.Message}",
                    0,
                    0,
                    0,
                    0,
                    null,
                    Array.Empty<ProfileTopAppStat>(),
                    Array.Empty<ProfileRecentActivityStat>()));
            }
        }

        var grevstation = sources.FirstOrDefault(source =>
            string.Equals(source.SourceId, "grev-home", StringComparison.OrdinalIgnoreCase));

        var totalSeconds = grevstation?.TotalSeconds ?? 0;
        var completedSessions = grevstation?.CompletedSessions ?? 0;
        var activeSessions = grevstation?.ActiveSessions ?? 0;
        var uniqueApps = grevstation?.UniqueApps ?? 0;

        // Standalone profiles use Home progression; linked profiles use the shared balance.
        // Downloaded XP never enters the locally earned activity upload.
        var xp = GrevstationProgressionPolicy.CalculateXp(totalSeconds, completedSessions, uniqueApps);
        var progression = CalculateLevel(xp);
        var cloud = await Grevstation.Online.GrevDadAccountDataStore.ReadAsync(_paths,grevId,cancellationToken);
        if (cloud?.SharedProgression is { TotalXp: >= 0, HomeTotalXp: >= 0, XpPerLevel: 500 } shared)
        {
            // Show the last confirmed account balance on every linked surface.
            // Pending activity is uploaded separately and must not invent a different level.
            var total = shared.TotalXp;
            progression = new ProfileLevelProgress((int)Math.Min(int.MaxValue,total/500+1),total,total%500,500,(total%500)/5d);
        }
        var milestones=CalculateMilestones(totalSeconds,completedSessions,uniqueApps,progression.Level).ToList();
        foreach(var achievement in cloud?.Achievements ?? [])
        {
            var localId=achievement.Id.StartsWith("grev-home:",StringComparison.Ordinal) ? achievement.Id[10..] : null;
            var index=milestones.FindIndex(m=>m.MilestoneId==localId);
            if(index>=0) milestones[index]=milestones[index] with {IsEarned=true,ProgressValue=milestones[index].TargetValue,ProgressLabel="Unlocked • shared account"};
            else milestones.Add(new ProfileMilestoneStat(achievement.Id,achievement.Name,achievement.Description,true,1,1,$"Unlocked • {achievement.Source}"));
        }

        return new ProfileStatsSnapshot(
            progression,
            totalSeconds,
            completedSessions,
            activeSessions,
            uniqueApps,
            grevstation?.LastActivityAtUtc,
            grevstation?.TopApps ?? Array.Empty<ProfileTopAppStat>(),
            grevstation?.RecentActivity ?? Array.Empty<ProfileRecentActivityStat>(),
            milestones,
            sources);
    }

    public static ProfileLevelProgress CalculateLevel(long totalXp) =>
        GrevstationProgressionPolicy.CalculateLevel(totalXp);

    private static IReadOnlyList<ProfileMilestoneStat> CalculateMilestones(
        long totalSeconds,
        int completedSessions,
        int uniqueApps,
        int level)
    {
        var totalHours = totalSeconds / 3600L;
        return new[]
        {
            Milestone("first-session", "First Boot", "Complete your first managed app session.", completedSessions, 1, $"{Math.Min(completedSessions, 1)}/1 session"),
            Milestone("one-hour", "Settling In", "Track one hour in Grevstation.", totalHours, 1, $"{Math.Min(totalHours, 1)}/1 hour"),
            Milestone("ten-hours", "Regular", "Track ten hours in Grevstation.", totalHours, 10, $"{Math.Min(totalHours, 10)}/10 hours"),
            Milestone("hundred-hours", "Centurion", "Track one hundred hours in Grevstation.", totalHours, 100, $"{Math.Min(totalHours, 100)}/100 hours"),
            Milestone("five-apps", "Explorer", "Use five different managed apps.", uniqueApps, 5, $"{Math.Min(uniqueApps, 5)}/5 apps"),
            Milestone("twenty-apps", "Library Hopper", "Use twenty different managed apps.", uniqueApps, 20, $"{Math.Min(uniqueApps, 20)}/20 apps"),
            Milestone("fifty-sessions", "Session Veteran", "Complete fifty managed app sessions.", completedSessions, 50, $"{Math.Min(completedSessions, 50)}/50 sessions"),
            Milestone("level-five", "Level Five", "Reach Grev Level 5.", level, 5, $"Level {Math.Min(level, 5)}/5"),
            Milestone("level-ten", "Double Digits", "Reach Grev Level 10.", level, 10, $"Level {Math.Min(level, 10)}/10")
        };
    }

    private static ProfileMilestoneStat Milestone(
        string id,
        string title,
        string description,
        long progress,
        long target,
        string progressLabel) =>
        new(id, title, description, progress >= target, Math.Min(progress, target), target, progressLabel);
}

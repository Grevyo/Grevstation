using System.IO;
using System.Text.Json;
using Grevstation.Storage;

namespace Grevstation.Updates;

/// <summary>
/// Machine-wide update choices and state, kept in Data\update-preferences.json. Mirrors Grev
/// Home: an update is announced once a day, installs by itself at night unless switched off, and
/// if the PC was off overnight it installs at the next start.
/// </summary>
public sealed record UpdatePreferences
{
    public bool InstallAutomatically { get; init; } = true;
    public DateTimeOffset? LastCheckedAt { get; init; }
    /// <summary>Local date (yyyy-MM-dd) the "update ready" prompt was last put off.</summary>
    public string? PromptDismissedOn { get; init; }
    /// <summary>Version whose installer is downloaded and verified, and since when.</summary>
    public string? PreparedVersion { get; init; }
    public DateTimeOffset? PreparedAt { get; init; }
    public string? PreparedNotes { get; init; }
    /// <summary>Guards against a loop if an installer keeps failing.</summary>
    public string? LastAttemptVersion { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    /// <summary>The version that last ran, so a finished update can be announced once.</summary>
    public string? LastRunVersion { get; init; }
}

public sealed class UpdatePreferencesStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UpdatePreferencesStore(AppPaths paths) => _file = Path.Combine(paths.Data, "update-preferences.json");

    public async Task<UpdatePreferences> GetAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_file)) return new UpdatePreferences();
            await using var stream = File.OpenRead(_file);
            return await JsonSerializer.DeserializeAsync<UpdatePreferences>(stream, JsonDefaults.IndentedWeb) ?? new UpdatePreferences();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new UpdatePreferences();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UpdatePreferences> UpdateAsync(Func<UpdatePreferences, UpdatePreferences> change)
    {
        var current = await GetAsync();
        var next = change(current);
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temporary = _file + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(next, JsonDefaults.IndentedWeb));
            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preferences are a convenience; never let a locked file break updating.
        }
        finally
        {
            _gate.Release();
        }

        return next;
    }
}

/// <summary>Pure decisions, so the schedule is testable without a clock or a window.</summary>
public static class UpdatePolicy
{
    public static readonly TimeSpan NightWindowStart = TimeSpan.FromHours(3);
    public static readonly TimeSpan NightWindowEnd = TimeSpan.FromHours(5);
    public static readonly TimeSpan RequiredIdle = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MissedNightGrace = TimeSpan.FromHours(20);
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(6);

    public static string Today(DateTime localNow) => localNow.ToString("yyyy-MM-dd");

    /// <summary>A stable per-machine delay of up to an hour, so PCs don't all download at once.</summary>
    public static TimeSpan Jitter(string machineName)
    {
        // string.GetHashCode is randomised per process, so use FNV-1a for a value that stays put.
        var hash = 2166136261u;
        foreach (var character in machineName.ToUpperInvariant())
        {
            hash ^= character;
            hash *= 16777619u;
        }

        return TimeSpan.FromMinutes(hash % 60);
    }

    public static bool CanAttempt(UpdatePreferences preferences, string version, DateTimeOffset now) =>
        !string.Equals(preferences.LastAttemptVersion, version, StringComparison.OrdinalIgnoreCase) ||
        preferences.LastAttemptAt is not { } at || now - at >= RetryAfterFailure;

    public static bool ShouldInstallOvernight(
        UpdatePreferences preferences, string? preparedVersion, DateTime localNow, TimeSpan jitter,
        bool appsRunning, TimeSpan idleFor, DateTimeOffset now)
    {
        if (!preferences.InstallAutomatically || preparedVersion is null || appsRunning || idleFor < RequiredIdle) return false;
        if (!CanAttempt(preferences, preparedVersion, now)) return false;
        var time = localNow.TimeOfDay;
        return time >= NightWindowStart + jitter && time < NightWindowEnd + jitter;
    }

    /// <summary>The PC was off (or busy) all night: install when Grevstation next starts.</summary>
    public static bool ShouldInstallAtStartup(UpdatePreferences preferences, DateTimeOffset now)
    {
        if (!preferences.InstallAutomatically || preferences.PreparedVersion is null || preferences.PreparedAt is not { } since) return false;
        return now - since >= MissedNightGrace && CanAttempt(preferences, preferences.PreparedVersion, now);
    }

    public static bool ShouldPrompt(UpdatePreferences preferences, bool updateAvailable, DateTime localNow) =>
        updateAvailable && !string.Equals(preferences.PromptDismissedOn, Today(localNow), StringComparison.Ordinal);

    /// <summary>Returns the version to announce as freshly installed, or null.</summary>
    public static string? JustUpdatedTo(UpdatePreferences preferences, Version current)
    {
        if (!Version.TryParse(preferences.LastRunVersion, out var previous)) return null;
        return current > previous ? current.ToString(3) : null;
    }
}

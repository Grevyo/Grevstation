using System.IO;
using System.Text.Json;
using Grevstation.Storage;

namespace Grevstation.Games;

/// <summary>
/// Adds new games from the machine's own Games folders without a manual scan. Only games whose
/// console is certain (inside a folder named after the console, or a file type only one console
/// uses) are added; anything ambiguous still waits for the reviewed Scan a Folder flow, because a
/// wrongly guessed console makes a game that cannot launch. Every path added is remembered per
/// profile, so a game the player removes is never added back.
/// </summary>
public sealed class GameAutoAddService
{
    public const int MaximumPerRun = 500;
    private readonly AppPaths _paths;

    public GameAutoAddService(AppPaths paths) => _paths = paths;

    private string SwitchFile => Path.Combine(_paths.Data, "game-auto-add-off");

    public bool IsEnabled => !File.Exists(SwitchFile);

    public void SetEnabled(bool enabled)
    {
        try
        {
            if (enabled) File.Delete(SwitchFile);
            else
            {
                Directory.CreateDirectory(_paths.Data);
                File.WriteAllText(SwitchFile, "Automatic game adding was switched off in Settings > Game Scanning.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Candidates that are safe to add without review, minus anything added before.</summary>
    public static IReadOnlyList<GameScanCandidate> PickNew(GameScanReport report, IReadOnlySet<string> addedBefore) =>
        report.Candidates
            .Where(candidate => candidate.Platform is not null && candidate.Confidence != GameScanConfidence.Ambiguous)
            .Where(candidate => !addedBefore.Contains(Normalize(candidate.SourcePath)))
            .Take(MaximumPerRun)
            .ToArray();

    private string HistoryFile(string grevId) => Path.Combine(_paths.GetProfileRoot(grevId), "auto-added-games.json");

    public async Task<HashSet<string>> GetAddedBeforeAsync(string grevId)
    {
        try
        {
            var file = HistoryFile(grevId);
            if (!File.Exists(file)) return new(StringComparer.OrdinalIgnoreCase);
            await using var stream = File.OpenRead(file);
            var paths = await JsonSerializer.DeserializeAsync<string[]>(stream) ?? [];
            return new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task RememberAsync(string grevId, IEnumerable<string> paths)
    {
        var all = await GetAddedBeforeAsync(grevId);
        foreach (var path in paths) all.Add(Normalize(path));
        try
        {
            var file = HistoryFile(grevId);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file + ".tmp", JsonSerializer.Serialize(all.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static string Normalize(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }
}

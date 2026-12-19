using System.IO;
using System.Text.Json;
using Grevstation.Storage;

namespace Grevstation.Profiles;

/// <summary>The games a player picked for Your Games, by library game ID.</summary>
public sealed record YourGamesDocument(int SchemaVersion, IReadOnlyList<string> GameIds);

/// <summary>
/// Per-GrevID "Your Games": the games the player chose out of everything Grevstation found on this
/// PC (All Games). The library itself lists every game on the drives; this list is only the IDs the
/// player added. The first read seeds it from the player's starred library games, so the games they
/// had already picked out carry over.
/// </summary>
public sealed class YourGamesService
{
    private const int SchemaVersion = 1;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly AppPaths _paths;
    private readonly FavouriteGameService _favourites;
    private readonly JsonSerializerOptions _json = JsonDefaults.IndentedWeb;

    public YourGamesService(AppPaths paths, FavouriteGameService? favourites = null)
    {
        _paths = paths;
        _favourites = favourites ?? new FavouriteGameService(paths);
    }

    public async Task<IReadOnlySet<string>> GetAsync(string grevId, CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return (await ReadOrSeedAsync(grevId, cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Adds or removes the game. Returns whether it is now in Your Games.</summary>
    public async Task<bool> SetAsync(string grevId, string gameId, bool inYourGames, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var ids = (await ReadOrSeedAsync(grevId, cancellationToken)).ToList();
            var present = ids.Any(id => string.Equals(id, gameId, StringComparison.OrdinalIgnoreCase));
            if (present == inYourGames) return inYourGames;
            if (inYourGames) ids.Add(gameId);
            else ids.RemoveAll(id => string.Equals(id, gameId, StringComparison.OrdinalIgnoreCase));
            await WriteAsync(grevId, ids, cancellationToken);
            return inYourGames;
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<bool> ToggleAsync(string grevId, string gameId, CancellationToken cancellationToken = default)
    {
        var current = (await GetAsync(grevId, cancellationToken)).Contains(gameId);
        return await SetAsync(grevId, gameId, !current, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> ReadOrSeedAsync(string grevId, CancellationToken cancellationToken)
    {
        var path = FilePath(grevId);
        if (File.Exists(path))
        {
            try
            {
                await using var stream = File.OpenRead(path);
                var document = await JsonSerializer.DeserializeAsync<YourGamesDocument>(stream, _json, cancellationToken);
                if (document?.GameIds is { } ids)
                    return ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (JsonException)
            {
                CorruptDataQuarantine.TryPreserve(_paths, path, "YourGames", "Your Games JSON could not be parsed.", out _);
            }
            return [];
        }

        // First use: the games the player starred become Your Games.
        IReadOnlyList<string> seeded;
        try
        {
            seeded = FavouriteGameService.LibraryGameIds((await _favourites.GetAsync(grevId, cancellationToken)).Games).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            seeded = [];
        }
        await WriteAsync(grevId, seeded, cancellationToken);
        return seeded;
    }

    private async Task WriteAsync(string grevId, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var path = FilePath(grevId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, new YourGamesDocument(SchemaVersion, ids), _json, cancellationToken);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private string FilePath(string grevId) =>
        Path.Combine(_paths.GetProfilePresentation(grevId), "Library", "your-games.json");
}

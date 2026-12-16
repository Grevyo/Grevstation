using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grevstation.Storage;

namespace Grevstation.Games;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GamePlatform
{
    PlayStation3,
    PlayStationVita,
    PlayStation2,
    WiiU,
    Xbox,
    Xbox360,
    Arcade,
    Atari2600,
    Atari5200,
    Atari7800,
    AtariJaguar,
    AtariLynx,
    NintendoEntertainmentSystem,
    SuperNintendo,
    Nintendo64,
    GameBoy,
    GameBoyColor,
    GameBoyAdvance,
    NintendoDS,
    Nintendo3DS,
    GameCube,
    Wii,
    SegaMasterSystem,
    SegaGenesis,
    SegaGameGear,
    SegaCD,
    Sega32X,
    SegaSaturn,
    SegaDreamcast,
    PlayStation,
    PlayStationPortable,
    PcEngine,
    PcEngineCD,
    NeoGeoPocket,
    WonderSwan,
    Commodore64,
    CommodoreAmiga
}

public sealed record GameLibraryEntry(
    string GameId,
    string DisplayName,
    GamePlatform Platform,
    string SourcePath,
    DateTimeOffset AddedAtUtc,
    string? IconPath = null,
    string? TileMediaPath = null,
    string? BackgroundMediaPath = null,
    string? TileColor = null,
    GameConsoleLogoPosition ConsoleLogoPosition = GameConsoleLogoPosition.TopLeft,
    bool ConsoleLogoHasBackground = false,
    string? ConsoleLogoBackgroundColor = null,
    double ConsoleLogoScale = 1.0,
    string? ScrapeProvider = null,
    string? ScrapeTitle = null,
    string? ScrapeSummary = null,
    string? ScrapeArtworkUrl = null,
    DateTimeOffset? ScrapedAtUtc = null);

public enum GameVisualAssetSlot
{
    Icon,
    TileMedia,
    BackgroundMedia
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GameConsoleLogoPosition
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

public sealed record GamePresentationLayout(
    string TileColor,
    GameConsoleLogoPosition ConsoleLogoPosition,
    bool ConsoleLogoHasBackground,
    string ConsoleLogoBackgroundColor,
    double ConsoleLogoScale);

internal sealed record GameLibraryDocument(
    int SchemaVersion,
    IReadOnlyList<GameLibraryEntry> Games);

public sealed class GameLibraryService
{
    private const int SchemaVersion = 1;
    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly JsonSerializerOptions _json = JsonDefaults.IndentedWeb;

    public GameLibraryService(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<IReadOnlyList<GameLibraryEntry>> GetForProfileAsync(
        string grevId,
        CancellationToken cancellationToken = default)
    {
        var path = GetLibraryFile(grevId);
        if (!File.Exists(path))
        {
            return Array.Empty<GameLibraryEntry>();
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var document = await JsonSerializer.DeserializeAsync<GameLibraryDocument>(stream, _json, cancellationToken);
            if (document is null)
            {
                return RecoverOrThrow(path, "Game library contained no usable value.");
            }
            if (document.SchemaVersion > SchemaVersion)
            {
                throw new InvalidDataException(
                    $"Game library schema {document.SchemaVersion} is newer than this Grevstation build supports ({SchemaVersion}). The existing library was left untouched.");
            }
            if (document.SchemaVersion != SchemaVersion || document.Games is null)
            {
                return RecoverOrThrow(path, $"Game library used unsupported schema {document.SchemaVersion}.");
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<GameLibraryEntry>();
            foreach (var game in document.Games)
            {
                if (!IsValid(game) || !seenIds.Add(game.GameId))
                {
                    return RecoverOrThrow(path, "Game library contained invalid or duplicate entries.");
                }
                results.Add(game with { SourcePath = Path.GetFullPath(game.SourcePath) });
            }

            return results
                .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (JsonException ex)
        {
            return RecoverOrThrow(path, $"Game library JSON could not be parsed: {ex.Message}");
        }
    }

    public async Task<GameLibraryEntry> AddAsync(
        string grevId,
        GamePlatform platform,
        string sourcePath,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            _paths.EnsureProfileLayout(grevId);
            var fullPath = ValidateGamePath(platform, sourcePath);
            var games = (await GetForProfileAsync(grevId, cancellationToken)).ToList();

            var existing = games.FirstOrDefault(game => PathsEqual(game.SourcePath, fullPath));
            if (existing is not null)
            {
                return existing;
            }

            var name = NormalizeDisplayName(displayName, fullPath);
            var prefix = platform switch
            {
                GamePlatform.PlayStation2 => "game.ps2",
                _ => $"game.retroarch.{platform.ToString().ToLowerInvariant()}"
            };
            var entry = new GameLibraryEntry(
                $"{prefix}.{Guid.NewGuid():N}",
                name,
                platform,
                fullPath,
                DateTimeOffset.UtcNow);

            games.Add(entry);
            await WriteAsync(grevId, games, cancellationToken);
            return entry;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task RemoveAsync(
        string grevId,
        string gameId,
        CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            var games = (await GetForProfileAsync(grevId, cancellationToken)).ToList();
            var removed = games.RemoveAll(game => string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
            {
                return;
            }
            await WriteAsync(grevId, games, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<GameLibraryEntry> SaveDisplayNameAsync(
        string grevId,
        string gameId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        var normalized = displayName.Trim();
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Length > 100)
        {
            throw new InvalidOperationException("Game names must contain 1 to 100 characters.");
        }

        return await UpdateAsync(grevId, gameId, game => game with { DisplayName = normalized }, cancellationToken);
    }

    public async Task<GameLibraryEntry> SaveCustomAssetAsync(
        string grevId,
        string gameId,
        GameVisualAssetSlot slot,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(sourcePath);
        ValidateVisualAsset(source);
        var root = slot == GameVisualAssetSlot.Icon
            ? GetReusableIconRoot(grevId)
            : Path.Combine(_paths.GetProfileRoot(grevId), "Presentation", "Games", gameId);
        Directory.CreateDirectory(root);
        var stem = slot switch
        {
            GameVisualAssetSlot.Icon => "icon",
            GameVisualAssetSlot.TileMedia => "tile",
            GameVisualAssetSlot.BackgroundMedia => "background",
            _ => throw new ArgumentOutOfRangeException(nameof(slot))
        };
        var extension = Path.GetExtension(source).ToLowerInvariant();
        var target = slot == GameVisualAssetSlot.Icon
            ? Path.Combine(root, $"icon-{Guid.NewGuid():N}{extension}")
            : Path.Combine(root, stem + extension);
        var temporary = Path.Combine(root, $"{stem}-{Guid.NewGuid():N}{extension}.tmp");
        try
        {
            File.Copy(source, temporary, overwrite: false);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        foreach (var old in slot is GameVisualAssetSlot.TileMedia or GameVisualAssetSlot.BackgroundMedia
                     ? Directory.EnumerateFiles(root, stem + ".*")
                     : Array.Empty<string>())
        {
            if (!PathsEqual(old, target)) File.Delete(old);
        }

        return await UpdateAsync(
            grevId,
            gameId,
            game => slot switch
            {
                GameVisualAssetSlot.Icon => game with { IconPath = target },
                GameVisualAssetSlot.TileMedia => game with { TileMediaPath = target },
                GameVisualAssetSlot.BackgroundMedia => game with { BackgroundMediaPath = target },
                _ => game
            },
            cancellationToken);
    }

    public IReadOnlyList<string> GetReusableIcons(string grevId)
    {
        var root = GetReusableIconRoot(grevId);
        if (!Directory.Exists(root)) return Array.Empty<string>();
        return Directory.EnumerateFiles(root)
            .Where(path => IsSupportedVisualExtension(Path.GetExtension(path)))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToArray();
    }

    public Task<GameLibraryEntry> UseReusableIconAsync(
        string grevId,
        string gameId,
        string iconPath,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(GetReusableIconRoot(grevId)) + Path.DirectorySeparatorChar;
        var icon = Path.GetFullPath(iconPath);
        if (!icon.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(icon))
        {
            throw new InvalidOperationException("That reusable game icon is no longer available.");
        }
        return UpdateAsync(grevId, gameId, game => game with { IconPath = icon }, cancellationToken);
    }

    public Task<GameLibraryEntry> SaveScrapeDetailsAsync(
        string grevId,
        string gameId,
        GameArtworkSearchResult result,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(result.Provider) || result.Provider.Length > 60 ||
            string.IsNullOrWhiteSpace(result.Title) || result.Title.Length > 180 ||
            !Uri.TryCreate(result.ArtworkUrl, UriKind.Absolute, out var artworkUri) ||
            artworkUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("The selected scrape result is invalid.");
        }

        return UpdateAsync(grevId, gameId, game => game with
        {
            ScrapeProvider = result.Provider.Trim(),
            ScrapeTitle = result.Title.Trim(),
            ScrapeSummary = string.IsNullOrWhiteSpace(result.Summary)
                ? null
                : result.Summary.Trim()[..Math.Min(2000, result.Summary.Trim().Length)],
            ScrapeArtworkUrl = artworkUri.AbsoluteUri,
            ScrapedAtUtc = DateTimeOffset.UtcNow
        }, cancellationToken);
    }

    public async Task<GameLibraryEntry> ResetPresentationAsync(
        string grevId,
        string gameId,
        CancellationToken cancellationToken = default)
    {
        var updated = await UpdateAsync(
            grevId,
            gameId,
            game => game with
            {
                DisplayName = NormalizeDisplayName(null, game.SourcePath),
                IconPath = null,
                TileMediaPath = null,
                BackgroundMediaPath = null,
                TileColor = null,
                ConsoleLogoPosition = GameConsoleLogoPosition.TopLeft,
                ConsoleLogoHasBackground = false,
                ConsoleLogoBackgroundColor = null,
                ConsoleLogoScale = 1.0,
                ScrapeProvider = null,
                ScrapeTitle = null,
                ScrapeSummary = null,
                ScrapeArtworkUrl = null,
                ScrapedAtUtc = null
            },
            cancellationToken);
        var root = Path.Combine(_paths.GetProfileRoot(grevId), "Presentation", "Games", gameId);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        return updated;
    }

    public Task<GameLibraryEntry> SavePresentationLayoutAsync(
        string grevId,
        string gameId,
        GamePresentationLayout layout,
        CancellationToken cancellationToken = default)
    {
        var tileColor = NormalizeColor(layout.TileColor, "tile colour");
        var logoBackground = NormalizeColor(layout.ConsoleLogoBackgroundColor, "console-logo background colour");
        var scale = Math.Clamp(layout.ConsoleLogoScale, 0.5, 2.5);
        return UpdateAsync(grevId, gameId, game => game with
        {
            TileColor = tileColor,
            ConsoleLogoPosition = layout.ConsoleLogoPosition,
            ConsoleLogoHasBackground = layout.ConsoleLogoHasBackground,
            ConsoleLogoBackgroundColor = logoBackground,
            ConsoleLogoScale = scale
        }, cancellationToken);
    }

    private static string NormalizeColor(string value, string label)
    {
        var color = value.Trim();
        if (color.Length != 7 || color[0] != '#' ||
            !int.TryParse(color[1..], System.Globalization.NumberStyles.HexNumber, null, out _))
        {
            throw new InvalidOperationException($"The {label} must use #RRGGBB format.");
        }
        return color.ToUpperInvariant();
    }

    private string GetReusableIconRoot(string grevId) =>
        Path.Combine(_paths.GetProfileRoot(grevId), "Presentation", "GameIcons");

    private async Task<GameLibraryEntry> UpdateAsync(
        string grevId,
        string gameId,
        Func<GameLibraryEntry, GameLibraryEntry> update,
        CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            var games = (await GetForProfileAsync(grevId, cancellationToken)).ToList();
            var index = games.FindIndex(game => string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("That game is no longer in this GrevID's library.");
            games[index] = update(games[index]);
            await WriteAsync(grevId, games, cancellationToken);
            return games[index];
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static void ValidateVisualAsset(string source)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("That image file no longer exists.", source);
        var extension = Path.GetExtension(source);
        if (!IsSupportedVisualExtension(extension))
        {
            throw new InvalidDataException("Choose a PNG, JPG, JPEG, BMP, or GIF image.");
        }
        if (new FileInfo(source).Length > 25L * 1024L * 1024L)
        {
            throw new InvalidDataException("Game artwork must be 25 MB or smaller.");
        }
    }

    private static bool IsSupportedVisualExtension(string extension) =>
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".gif", StringComparison.OrdinalIgnoreCase);

    public static string GetPlatformDisplayName(GamePlatform platform) => platform switch
    {
        GamePlatform.PlayStation3 => "PlayStation 3",
        GamePlatform.PlayStationVita => "PlayStation Vita",
        GamePlatform.PlayStation2 => "PlayStation 2",
        GamePlatform.WiiU => "Nintendo Wii U",
        GamePlatform.Xbox => "Original Xbox",
        GamePlatform.Xbox360 => "Xbox 360",
        GamePlatform.Arcade => "Arcade",
        GamePlatform.Atari2600 => "Atari 2600",
        GamePlatform.Atari5200 => "Atari 5200",
        GamePlatform.Atari7800 => "Atari 7800",
        GamePlatform.AtariJaguar => "Atari Jaguar",
        GamePlatform.AtariLynx => "Atari Lynx",
        GamePlatform.NintendoEntertainmentSystem => "Nintendo Entertainment System",
        GamePlatform.SuperNintendo => "Super Nintendo",
        GamePlatform.Nintendo64 => "Nintendo 64",
        GamePlatform.GameBoy => "Game Boy",
        GamePlatform.GameBoyColor => "Game Boy Color",
        GamePlatform.GameBoyAdvance => "Game Boy Advance",
        GamePlatform.NintendoDS => "Nintendo DS",
        GamePlatform.Nintendo3DS => "Nintendo 3DS",
        GamePlatform.GameCube => "Nintendo GameCube",
        GamePlatform.Wii => "Nintendo Wii",
        GamePlatform.SegaMasterSystem => "Sega Master System",
        GamePlatform.SegaGenesis => "Sega Mega Drive / Genesis",
        GamePlatform.SegaGameGear => "Sega Game Gear",
        GamePlatform.SegaCD => "Sega CD / Mega-CD",
        GamePlatform.Sega32X => "Sega 32X",
        GamePlatform.SegaSaturn => "Sega Saturn",
        GamePlatform.SegaDreamcast => "Sega Dreamcast",
        GamePlatform.PlayStation => "PlayStation",
        GamePlatform.PlayStationPortable => "PlayStation Portable",
        GamePlatform.PcEngine => "PC Engine / TurboGrafx-16",
        GamePlatform.PcEngineCD => "PC Engine CD / TurboGrafx-CD",
        GamePlatform.NeoGeoPocket => "Neo Geo Pocket / Color",
        GamePlatform.WonderSwan => "WonderSwan / Color",
        GamePlatform.Commodore64 => "Commodore 64",
        GamePlatform.CommodoreAmiga => "Commodore Amiga",
        _ => platform.ToString()
    };

    public static IReadOnlySet<string> GetSupportedExtensions(GamePlatform platform) => platform switch
    {
        GamePlatform.PlayStation3 => Extensions(".self", ".elf"),
        // Vita3K installs a .vpk the first time it is started. Installed games are accepted too, by
        // their folder layout (see VitaGames).
        GamePlatform.PlayStationVita => Extensions(".vpk"),
        GamePlatform.PlayStation2 => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".iso", ".chd", ".cue", ".bin", ".img", ".cso", ".zso", ".gz", ".mdf", ".nrg", ".isz"
        },
        GamePlatform.Arcade => Extensions(".zip", ".7z", ".chd"),
        GamePlatform.Atari2600 => Extensions(".a26", ".bin", ".zip", ".7z"),
        GamePlatform.Atari5200 => Extensions(".a52", ".bin", ".rom", ".zip", ".7z"),
        GamePlatform.Atari7800 => Extensions(".a78", ".bin", ".zip", ".7z"),
        GamePlatform.AtariJaguar => Extensions(".j64", ".jag", ".rom", ".abs", ".cof", ".zip", ".7z"),
        GamePlatform.AtariLynx => Extensions(".lnx", ".o", ".zip", ".7z"),
        GamePlatform.NintendoEntertainmentSystem => Extensions(".nes", ".fds", ".unf", ".unif", ".zip", ".7z"),
        GamePlatform.SuperNintendo => Extensions(".sfc", ".smc", ".fig", ".swc", ".zip", ".7z"),
        GamePlatform.Nintendo64 => Extensions(".z64", ".n64", ".v64", ".zip", ".7z"),
        GamePlatform.GameBoy => Extensions(".gb", ".zip", ".7z"),
        GamePlatform.GameBoyColor => Extensions(".gbc", ".zip", ".7z"),
        GamePlatform.GameBoyAdvance => Extensions(".gba", ".zip", ".7z"),
        GamePlatform.NintendoDS => Extensions(".nds", ".zip", ".7z"),
        GamePlatform.Nintendo3DS => Extensions(".3ds", ".3dsx", ".cci", ".cxi", ".app"),
        GamePlatform.GameCube or GamePlatform.Wii => Extensions(".iso", ".gcm", ".gcz", ".rvz", ".wia", ".wbfs", ".dol", ".elf"),
        GamePlatform.WiiU => Extensions(".wua", ".wud", ".wux", ".rpx"),
        GamePlatform.Xbox or GamePlatform.Xbox360 => Extensions(".iso", ".xex"),
        GamePlatform.SegaMasterSystem => Extensions(".sms", ".bin", ".rom", ".zip", ".7z"),
        GamePlatform.SegaGenesis => Extensions(".md", ".gen", ".bin", ".smd", ".zip", ".7z"),
        GamePlatform.SegaGameGear => Extensions(".gg", ".bin", ".zip", ".7z"),
        GamePlatform.SegaCD => Extensions(".cue", ".chd", ".iso", ".bin"),
        GamePlatform.Sega32X => Extensions(".32x", ".bin", ".zip", ".7z"),
        GamePlatform.SegaSaturn => Extensions(".cue", ".chd", ".iso", ".ccd", ".mds"),
        GamePlatform.SegaDreamcast => Extensions(".cue", ".chd", ".cdi", ".gdi"),
        GamePlatform.PlayStation => Extensions(".cue", ".chd", ".pbp", ".iso", ".ccd", ".m3u"),
        GamePlatform.PlayStationPortable => Extensions(".iso", ".cso", ".pbp", ".elf"),
        GamePlatform.PcEngine => Extensions(".pce", ".zip", ".7z"),
        GamePlatform.PcEngineCD => Extensions(".cue", ".chd", ".ccd", ".toc", ".m3u"),
        GamePlatform.NeoGeoPocket => Extensions(".ngp", ".ngc", ".zip", ".7z"),
        GamePlatform.WonderSwan => Extensions(".ws", ".wsc", ".zip", ".7z"),
        GamePlatform.Commodore64 => Extensions(".d64", ".d71", ".d81", ".t64", ".tap", ".crt", ".prg", ".zip"),
        GamePlatform.CommodoreAmiga => Extensions(".adf", ".adz", ".dms", ".fdi", ".ipf", ".hdf", ".lha", ".zip"),
        _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    };

    private static IReadOnlySet<string> Extensions(params string[] values) =>
        new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);

    public static bool IsSourceAvailable(GameLibraryEntry game) =>
        !string.IsNullOrWhiteSpace(game.SourcePath) && File.Exists(game.SourcePath);

    private async Task WriteAsync(
        string grevId,
        IReadOnlyList<GameLibraryEntry> games,
        CancellationToken cancellationToken)
    {
        var path = GetLibraryFile(grevId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        var document = new GameLibraryDocument(SchemaVersion, games);

        try
        {
            await using (var stream = new FileStream(
                             temporary,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             16 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, document, _json, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private IReadOnlyList<GameLibraryEntry> RecoverOrThrow(string path, string reason)
    {
        if (!CorruptDataQuarantine.TryPreserve(_paths, path, "GameLibrary", reason, out _))
        {
            throw new InvalidDataException(
                "Grevstation found an invalid game library but could not preserve a recovery copy. The library was left untouched.");
        }
        return Array.Empty<GameLibraryEntry>();
    }

    private string GetLibraryFile(string grevId) =>
        Path.Combine(_paths.GetProfileRoot(grevId), "Library", "games.json");

    private static string ValidateGamePath(GamePlatform platform, string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new ArgumentException("Choose a game file first.", nameof(sourcePath));
        }

        var fullPath = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The selected game file no longer exists.", fullPath);
        }

        var extension = Path.GetExtension(fullPath);
        if (!GetSupportedExtensions(platform).Contains(extension) &&
            !IsFolderBoot(platform, fullPath))
        {
            throw new InvalidDataException(
                $"{GetPlatformDisplayName(platform)} does not accept '{extension}' files in this Grevstation build.");
        }
        return fullPath;
    }

    private static string NormalizeDisplayName(string? displayName, string fullPath)
    {
        var name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(fullPath)
            : displayName.Trim();
        name = name.Replace('_', ' ').Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "PlayStation 2 Game";
        }
        return name.Length <= 100 ? name : name[..100].TrimEnd();
    }

    private static bool IsValid(GameLibraryEntry game)
    {
        if (game is null || string.IsNullOrWhiteSpace(game.GameId) || game.GameId.Length > 80 ||
            game.GameId.Any(character =>
                !(character is >= 'a' and <= 'z') &&
                !(character is >= '0' and <= '9') &&
                character is not '.' and not '-') ||
            string.IsNullOrWhiteSpace(game.DisplayName) || game.DisplayName.Length > 100 ||
            string.IsNullOrWhiteSpace(game.SourcePath) || !Path.IsPathRooted(game.SourcePath) ||
            game.AddedAtUtc == default)
        {
            return false;
        }

        return GetSupportedExtensions(game.Platform).Contains(Path.GetExtension(game.SourcePath)) ||
               IsFolderBoot(game.Platform, game.SourcePath);
    }

    private static bool IsFolderBoot(GamePlatform platform, string path) =>
        platform == GamePlatform.PlayStation3 && IsPlayStation3FolderBoot(path) ||
        platform == GamePlatform.PlayStationVita && VitaGames.IsInstalledBoot(path);

    /// <summary>
    /// A PS3 disc dumped as a folder boots from <c>PS3_GAME\USRDIR\EBOOT.BIN</c>, which RPCS3
    /// opens directly. Only that exact layout counts, so ordinary .bin files never become PS3 games.
    /// </summary>
    public static bool IsPlayStation3FolderBoot(string path)
    {
        var usrdir = Path.GetDirectoryName(path);
        var ps3Game = usrdir is null ? null : Path.GetDirectoryName(usrdir);
        return Path.GetFileName(path).Equals("EBOOT.BIN", StringComparison.OrdinalIgnoreCase) &&
               usrdir is not null && Path.GetFileName(usrdir).Equals("USRDIR", StringComparison.OrdinalIgnoreCase) &&
               ps3Game is not null && Path.GetFileName(ps3Game).Equals("PS3_GAME", StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

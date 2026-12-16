using System.IO;
using System.IO.Compression;

namespace Grevstation.Games;

/// <summary>
/// PS Vita games live inside Vita3K, in <c>ux0\app\TITLEID</c>. A library entry is either one of
/// those installed games or a .vpk package, which Vita3K installs the first time it is started.
/// </summary>
public static class VitaGames
{
    private const long MaximumSfoBytes = 64 * 1024;

    private sealed record Package(string TitleId, string LastFile);

    /// <summary>Only the exact installed layout counts, so ordinary eboot.bin files never become Vita games.</summary>
    public static bool IsInstalledBoot(string path) => InstalledTitleId(path) is not null;

    public static string? InstalledTitleId(string path)
    {
        if (!string.Equals(Path.GetFileName(path), "eboot.bin", StringComparison.OrdinalIgnoreCase)) return null;
        var title = Path.GetDirectoryName(path);
        var app = Path.GetDirectoryName(title);
        var ux0 = Path.GetDirectoryName(app);
        return string.Equals(Path.GetFileName(app), "app", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Path.GetFileName(ux0), "ux0", StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(title) is { } id && IsTitleId(id)
            ? id
            : null;
    }

    /// <summary>Title IDs go on Vita3K's command line, so nothing but plain letters and digits is accepted.</summary>
    private static bool IsTitleId(string id) =>
        id.Length is >= 4 and <= 32 && id[0] != '-' && id.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-');

    /// <summary>The games already installed in a profile's Vita3K, named from their own details file.</summary>
    public static IReadOnlyList<GameScanCandidate> FindInstalled(string dataRoot, IReadOnlyList<GameLibraryEntry> library)
    {
        var apps = Path.Combine(dataRoot, "ux0", "app");
        if (!Directory.Exists(apps)) return [];
        // A .vpk in the library becomes an installed game after its first start: still one tile.
        var known = library.Where(game => game.Platform == GamePlatform.PlayStationVita)
            .Select(game => InstalledTitleId(game.SourcePath) ?? ReadPackage(game.SourcePath)?.TitleId)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<GameScanCandidate>();
        foreach (var folder in Directory.EnumerateDirectories(apps))
        {
            var boot = Path.Combine(folder, "eboot.bin");
            // NPXS titles are Sony's own system apps.
            if (InstalledTitleId(boot) is not { } id || known.Contains(id) || !File.Exists(boot) ||
                id.StartsWith("NPXS", StringComparison.OrdinalIgnoreCase)) continue;
            var details = new FileInfo(Path.Combine(folder, "sce_sys", "param.sfo"));
            var title = details.Exists && details.Length <= MaximumSfoBytes
                ? GameScanService.ReadSfoText(File.ReadAllBytes(details.FullName), "TITLE")
                : null;
            found.Add(new GameScanCandidate(boot, title ?? id, id, GamePlatform.PlayStationVita,
                [GamePlatform.PlayStationVita], GameScanConfidence.FolderName));
        }
        return found;
    }

    /// <summary>
    /// Vita3K's plain window: it opens straight into the game, full screen, and closes with it, so
    /// no mouse-driven menu is left behind.
    /// </summary>
    public static string LaunchArguments(string sourcePath, string dataRoot)
    {
        const string window = "--fullscreen --frontend sdl";
        if (InstalledTitleId(sourcePath) is { } installed)
        {
            return File.Exists(Path.Combine(dataRoot, "ux0", "app", installed, "eboot.bin"))
                ? $"{window} --installed-path {installed}"
                : throw new InvalidOperationException("This game is not installed in this profile's Vita3K.");
        }

        var package = ReadPackage(sourcePath)
                      ?? throw new InvalidOperationException("This .vpk file is damaged or is not a PS Vita game package.");
        // Starting a .vpk again would reinstall it, so that is only done until the install is complete.
        var target = Path.Combine(dataRoot, "ux0", "app", package.TitleId);
        return File.Exists(Path.Combine(target, "eboot.bin")) && File.Exists(Path.Combine(target, package.LastFile))
            ? $"{window} --installed-path {package.TitleId}"
            : $"{window} \"{sourcePath}\"";
    }

    private static Package? ReadPackage(string path)
    {
        if (!Path.GetExtension(path).Equals(".vpk", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        try
        {
            using var archive = ZipFile.OpenRead(path);
            const string details = "sce_sys/param.sfo";
            var entry = archive.Entries
                .Where(item => item.FullName.Equals(details, StringComparison.OrdinalIgnoreCase) ||
                               item.FullName.EndsWith("/" + details, StringComparison.OrdinalIgnoreCase))
                .MinBy(item => item.FullName.Length);
            if (entry is null || entry.Length > MaximumSfoBytes) return null;
            using var stream = entry.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            if (GameScanService.ReadSfoText(copy.ToArray(), "TITLE_ID") is not { } id || !IsTitleId(id)) return null;
            // Vita3K unpacks in order, so the last file being there means the install finished.
            var prefix = entry.FullName[..^details.Length];
            var last = archive.Entries.Last(item => item.Name.Length > 0 && item.FullName.StartsWith(prefix, StringComparison.Ordinal));
            return new Package(id, last.FullName[prefix.Length..].Replace('/', Path.DirectorySeparatorChar));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
}

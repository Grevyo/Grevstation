using System.IO;
using System.Text;

namespace Grevstation.Games;

/// <summary>
/// Until 0.27.0, games started from the library ran RetroArch without the profile's own settings
/// file, so RetroArch used the one beside retroarch.exe and saved there. Those saves are copied
/// once into the profile's own folders, where RetroArch, cloud saves and app updates expect them.
/// Nothing is deleted, and when both places hold the same save the newer one is used and the older
/// one is kept next to it.
/// </summary>
public static class RetroArchSaveMigration
{
    internal const string MarkerName = "grevstation-saves-moved.applied";

    /// <summary>The profile's settings file, or null when RetroArch has not been set up for it.</summary>
    public static string? FindConfig(string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return null;
        var config = Path.Combine(dataRoot, "retroarch.cfg");
        return File.Exists(config) ? config : null;
    }

    /// <summary>
    /// Returns how many files were copied. Throws when a save can't be copied, so a game never
    /// starts on an older save without saying so; the next attempt carries on where this stopped.
    /// </summary>
    public static int Run(string binaryRoot, string? dataRoot)
    {
        if (FindConfig(dataRoot) is not { } config) return 0;
        var marker = Path.Combine(dataRoot!, MarkerName);
        if (File.Exists(marker)) return 0;

        var legacyConfig = Path.Combine(binaryRoot, "retroarch.cfg");
        var copied = new List<string>();
        var states = ReadFolder(config, "savestate_directory", binaryRoot);
        foreach (var (key, standard) in new[] { ("savefile_directory", "saves"), ("savestate_directory", "states") })
        {
            if (ReadFolder(config, key, binaryRoot) is not { } target) continue;
            var sources = new[] { Path.Combine(binaryRoot, standard), ReadFolder(legacyConfig, key, binaryRoot) }
                .OfType<string>().Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                // A folder inside (or around) the target would copy into itself.
                if (!Directory.Exists(source) || Contains(source, target) || Contains(target, source)) continue;
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var destination = Path.Combine(target, Path.GetRelativePath(source, file));
                    if (CopyIfNewer(file, destination)) copied.Add(destination);
                }
            }
        }

        if (states is not null) SetAsideOlderResumePoints(copied, states);
        File.WriteAllText(marker, $"Copied {copied.Count} RetroArch save file(s) into this profile on {DateTimeOffset.Now:u}.");
        return copied.Count;
    }

    private static bool CopyIfNewer(string source, string destination)
    {
        var written = File.GetLastWriteTimeUtc(source);
        if (File.Exists(destination))
        {
            if (File.GetLastWriteTimeUtc(destination) >= written) return false;
            File.Copy(destination, FreeName(destination), overwrite: false);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + ".grevstation-copy";
        File.Copy(source, temporary, overwrite: true);
        File.SetLastWriteTimeUtc(temporary, written);
        File.Move(temporary, destination, overwrite: true);
        return true;
    }

    /// <summary>
    /// Quick resume loads "Game.state.auto" over the save. One that is older than the save just
    /// copied in would quietly take the player back, so it is renamed and the game starts from its save.
    /// </summary>
    private static void SetAsideOlderResumePoints(IReadOnlyList<string> copied, string states)
    {
        if (!Directory.Exists(states)) return;
        var saves = copied.Where(path => !Contains(states, path))
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Max(File.GetLastWriteTimeUtc), StringComparer.OrdinalIgnoreCase);
        foreach (var state in Directory.EnumerateFiles(states, "*.state.auto", SearchOption.AllDirectories).ToArray())
        {
            var game = Path.GetFileName(state)[..^".state.auto".Length];
            if (saves.TryGetValue(game, out var saved) && File.GetLastWriteTimeUtc(state) < saved)
                File.Move(state, FreeName(state));
        }
    }

    private static string FreeName(string path)
    {
        var candidate = path + ".before-move";
        for (var number = 2; File.Exists(candidate); number++) candidate = $"{path}.before-move-{number}";
        return candidate;
    }

    /// <summary>Reads a folder setting. RetroArch writes folders beside its exe as ":\saves".</summary>
    private static string? ReadFolder(string config, string key, string binaryRoot)
    {
        if (!File.Exists(config)) return null;
        foreach (var line in File.ReadLines(config, Encoding.UTF8))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || line[..separator].Trim() != key) continue;
            var value = line[(separator + 1)..].Trim().Trim('"').Replace("\\\\", "\\");
            if (value.Length == 0 || value == "default") return null;
            if (value.StartsWith(":\\", StringComparison.Ordinal) || value.StartsWith(":/", StringComparison.Ordinal))
                return Path.GetFullPath(Path.Combine(binaryRoot, value[2..]));
            return Path.IsPathFullyQualified(value) ? Path.GetFullPath(value) : null;
        }
        return null;
    }

    private static bool Contains(string folder, string path)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar).StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }
}

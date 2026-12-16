using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Grevstation.Games.PlayTogether;

/// <summary>
/// Identifies a game by its contents, so two consoles can tell whether they hold the same game
/// without sending the file, its name or its folder. A zipped and an unzipped copy match.
/// </summary>
public static class GameFingerprint
{
    private const long MaximumBytes = 1024L * 1024 * 1024;
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Modified), string> Known = new();

    public static string Compute(string path, GamePlatform platform)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("The game file is missing or the drive is unavailable.", path);
        if (file.Length > MaximumBytes) throw new InvalidDataException("This game is too large for Play together.");
        return Known.GetOrAdd((file.FullName, file.Length, file.LastWriteTimeUtc), _ => ComputeUncached(file, platform));
    }

    private static string ComputeUncached(FileInfo file, GamePlatform platform)
    {
        if (!file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var raw = file.OpenRead();
            return Convert.ToHexStringLower(SHA256.HashData(raw));
        }

        using var archive = ZipFile.OpenRead(file.FullName);
        var entries = archive.Entries.Where(entry => entry.Name.Length > 0).ToArray();
        if (platform != GamePlatform.Arcade && entries.Length == 1)
        {
            if (entries[0].Length > MaximumBytes) throw new InvalidDataException("This game is too large for Play together.");
            using var only = entries[0].Open();
            return Convert.ToHexStringLower(SHA256.HashData(only));
        }

        // An arcade game is a set of chips, found by the zip's own name. The same set zipped by two
        // different tools has different bytes, so compare what is inside it.
        var manifest = new StringBuilder();
        if (platform == GamePlatform.Arcade) manifest.Append(file.Name.ToLowerInvariant()).Append('\n');
        foreach (var line in entries
                     .Select(entry => $"{entry.FullName.ToLowerInvariant()}|{entry.Crc32:x8}|{entry.Length}\n")
                     .Order(StringComparer.Ordinal))
            manifest.Append(line);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())));
    }
}

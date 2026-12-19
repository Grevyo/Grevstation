using System.IO;
using System.Text;
using System.Text.Json;
using Grevstation.Storage;

namespace Grevstation.Games;

/// <summary>
/// RetroAchievements for one GrevID. Grevstation keeps only the username, on this PC
/// (Connections\retroachievements.json), and writes it into that profile's own RetroArch config
/// before a game starts, with achievements switched on. The player signs in once inside RetroArch
/// (L3 + R3 → Settings → Achievements → Password); RetroArch swaps the password for a sign-in token
/// in that profile's config. Grevstation never asks for, reads or stores the password.
/// </summary>
public sealed class RetroAchievementsSetup
{
    private const int MaxUsernameLength = 32;
    private readonly AppPaths _paths;

    public RetroAchievementsSetup(AppPaths paths) => _paths = paths;

    private sealed record StoredAccount(string? Username);

    public string GetRetroArchConfigPath(string grevId) =>
        Path.Combine(_paths.GetProfileAppDataRoot(grevId, "retroarch"), "retroarch.cfg");

    public string? GetUsername(string grevId)
    {
        var path = StorePath(grevId);
        if (!File.Exists(path)) return null;
        try
        {
            var stored = JsonSerializer.Deserialize<StoredAccount>(File.ReadAllText(path), JsonDefaults.Indented);
            return Normalize(stored?.Username);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Saves (or with null, removes) the username and updates RetroArch right away if it is installed.</summary>
    public void SetUsername(string grevId, string? username)
    {
        var normalized = Normalize(username);
        if (username is not null && normalized is null)
            throw new InvalidOperationException("A RetroAchievements username is 2 to 32 letters, numbers or underscores.");
        var path = StorePath(grevId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (normalized is null)
        {
            if (File.Exists(path)) File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new StoredAccount(normalized), JsonDefaults.Indented), new UTF8Encoding(false));
        }

        var config = GetRetroArchConfigPath(grevId);
        if (File.Exists(config)) ApplyToConfig(config, normalized);
    }

    /// <summary>Called before a RetroArch game starts, so the config always matches the saved username.</summary>
    public void ApplyBeforeLaunch(string grevId, string configPath)
    {
        if (!File.Exists(configPath)) return;
        var username = GetUsername(grevId);
        // Nothing saved: leave whatever the player set up inside RetroArch alone.
        if (username is null) return;
        ApplyToConfig(configPath, username);
    }

    public RetroAchievementsStatus GetStatus(string grevId)
    {
        var username = GetUsername(grevId);
        var config = GetRetroArchConfigPath(grevId);
        if (!File.Exists(config)) return new(username, RetroArchInstalled: false, SignedIn: false);
        var values = ReadValues(config);
        var signedIn = username is not null &&
                       string.Equals(values.GetValueOrDefault("cheevos_username"), username, StringComparison.OrdinalIgnoreCase) &&
                       !string.IsNullOrWhiteSpace(values.GetValueOrDefault("cheevos_token"));
        return new(username, RetroArchInstalled: true, signedIn);
    }

    /// <summary>
    /// Switches achievements on for the username, or off with null. A different username clears the
    /// old sign-in token and any saved password, because those belong to the other account.
    /// </summary>
    internal static void ApplyToConfig(string configPath, string? username)
    {
        var lines = File.ReadAllLines(configPath).ToList();
        var current = ReadValues(lines).GetValueOrDefault("cheevos_username");
        var accountChanged = !string.Equals(current ?? "", username ?? "", StringComparison.OrdinalIgnoreCase);
        Set(lines, "cheevos_enable", username is null ? "false" : "true");
        Set(lines, "cheevos_username", username ?? "");
        if (accountChanged)
        {
            Set(lines, "cheevos_token", "");
            Set(lines, "cheevos_password", "");
        }

        File.WriteAllLines(configPath, lines, new UTF8Encoding(false));
    }

    internal static string? Normalize(string? username)
    {
        var trimmed = username?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length is < 2 or > MaxUsernameLength) return null;
        return trimmed.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') ? trimmed : null;
    }

    private string StorePath(string grevId) => Path.Combine(_paths.GetProfileConnections(grevId), "retroachievements.json");

    private static Dictionary<string, string> ReadValues(string configPath) => ReadValues(File.ReadAllLines(configPath));

    private static Dictionary<string, string> ReadValues(IEnumerable<string> lines)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var equals = line.IndexOf('=');
            if (equals <= 0 || line.TrimStart().StartsWith('#')) continue;
            values[line[..equals].Trim()] = line[(equals + 1)..].Trim().Trim('"');
        }
        return values;
    }

    private static void Set(List<string> lines, string key, string value)
    {
        var index = lines.FindIndex(line => line.TrimStart().StartsWith(key + " ", StringComparison.Ordinal) ||
                                            line.TrimStart().StartsWith(key + "=", StringComparison.Ordinal));
        var entry = $"{key} = \"{value}\"";
        if (index >= 0) lines[index] = entry;
        else lines.Add(entry);
    }
}

public sealed record RetroAchievementsStatus(string? Username, bool RetroArchInstalled, bool SignedIn);

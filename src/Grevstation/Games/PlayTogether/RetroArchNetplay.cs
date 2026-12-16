using System.Text;

namespace Grevstation.Games.PlayTogether;

/// <summary>
/// The settings and command line for one online game. They are handed to RetroArch as an extra
/// settings file for that run only, so the player's own RetroArch settings are never changed.
/// </summary>
public sealed record RetroArchNetplay(string SettingsFile, string Arguments, string CorePath)
{
    public static RetroArchNetplay PrepareHost(string folder, string corePath, string playerName, int bridgePort) =>
        Prepare(folder, corePath, playerName, "--host",
        [
            ("netplay_use_mitm_server", "true"),
            ("netplay_mitm_server", "custom"),
            ("netplay_custom_mitm_server", $"127.0.0.1|{bridgePort}")
        ]);

    public static RetroArchNetplay PrepareGuest(string folder, string corePath, string playerName, RetroArchJoin join)
    {
        if (!join.IsValid) throw new InvalidOperationException("Your friend's game sent join details Grevstation doesn't recognise.");
        var relay = RetroArchRelay.Find(join.Relay)!;
        // A guest plays on the host's save. Keep it well away from the guest's own saves.
        var saves = Path.Combine(folder, "GuestSaves");
        if (Directory.Exists(saves)) Directory.Delete(saves, recursive: true);
        Directory.CreateDirectory(saves);
        return Prepare(folder, corePath, playerName, $"--connect \"{relay.Host}|{relay.Port}|{join.Session}\"",
        [
            ("savefile_directory", saves),
            ("savefiles_in_content_dir", "false")
        ]);
    }

    private static RetroArchNetplay Prepare(string folder, string corePath, string playerName, string role,
        IEnumerable<(string Key, string Value)> extra)
    {
        Directory.CreateDirectory(folder);
        // Both consoles start from the core's own defaults: one different core option (a region, an
        // overclock) is enough to pull two games apart.
        var coreOptions = Path.Combine(folder, "core-options.cfg");
        File.Delete(coreOptions);
        (string Key, string Value)[] shared =
        [
            ("config_save_on_exit", "false"),
            ("netplay_public_announce", "false"),
            ("netplay_nat_traversal", "false"),
            ("netplay_password", ""),
            ("netplay_spectate_password", ""),
            ("netplay_start_as_spectator", "false"),
            ("savestate_auto_load", "false"),
            ("savestate_auto_save", "false"),
            ("rewind_enable", "false"),
            ("run_ahead_enabled", "false"),
            ("auto_overrides_enable", "false"),
            ("game_specific_options", "false"),
            ("global_core_options", "true"),
            ("core_options_path", coreOptions)
        ];
        var settings = new StringBuilder("# Written by Grevstation for one online game.\n");
        foreach (var (key, value) in shared.Concat(extra))
            settings.Append(key).Append(" = \"").Append(value).Append("\"\n");
        var file = Path.Combine(folder, "online.cfg");
        File.WriteAllText(file, settings.ToString(), new UTF8Encoding(false));
        return new RetroArchNetplay(file, $"--appendconfig \"{file}\" {role} --nick \"{SafeName(playerName)}\"", corePath);
    }

    /// <summary>RetroArch shows this to the other player. Plain characters only, as it goes on a command line.</summary>
    internal static string SafeName(string name)
    {
        var safe = new string(name.Where(letter => char.IsAsciiLetterOrDigit(letter) || letter is ' ' or '_' or '-').Take(31).ToArray()).Trim(' ', '-');
        return safe.Length == 0 ? "Player" : safe;
    }
}

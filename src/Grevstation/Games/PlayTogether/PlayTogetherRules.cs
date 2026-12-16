namespace Grevstation.Games.PlayTogether;

/// <summary>
/// Which games can be played online with a friend, and the one core both consoles use for them.
/// Only systems whose RetroArch core keeps two consoles exactly in step are listed: libretro marks
/// such cores "deterministic", and RetroArch refuses to start online play with any other.
/// </summary>
public static class PlayTogetherRules
{
    public const string RetroArchSystem = "retroarch";

    public static string? CoreFor(GamePlatform platform) => platform switch
    {
        GamePlatform.Arcade => "fbneo",
        GamePlatform.Atari2600 => "stella2014",
        GamePlatform.NintendoEntertainmentSystem => "mesen",
        GamePlatform.SuperNintendo => "snes9x",
        GamePlatform.SegaMasterSystem or GamePlatform.SegaGenesis => "genesis_plus_gx",
        GamePlatform.Sega32X => "picodrive",
        GamePlatform.PcEngine => "mednafen_pce_fast",
        _ => null
    };

    public static bool IsSupported(GamePlatform platform) => CoreFor(platform) is not null;
}

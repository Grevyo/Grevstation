using Grevstation.Apps;
using Grevstation.Store;

namespace Grevstation.Games;

public sealed class GameLaunchResolver
{
    public InstalledAppEntry Resolve(
        GameLibraryEntry game,
        IReadOnlyList<InstalledAppEntry> installedApps,
        string grevId,
        PlayTogether.RetroArchNetplay? online = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(installedApps);

        if (!GameLibraryService.IsSourceAvailable(game))
        {
            throw new FileNotFoundException("The game file is missing or the drive is unavailable.", game.SourcePath);
        }

        var hostAppId = GetHostAppId(game.Platform);
        return hostAppId switch
        {
            "pcsx2" => ResolvePlayStation2(game, installedApps, grevId),
            "retroarch" => ResolveRetroArch(game, installedApps, grevId, online),
            _ => ResolveStandalone(game, installedApps, grevId, hostAppId, GetStandaloneGameArguments(game.Platform))
        };
    }

    /// <summary>
    /// The emulator app that runs games of this platform. A launched game is tracked under its own
    /// GameId, but its save data (and therefore its cloud-save setting) belongs to this emulator.
    /// </summary>
    public static string GetHostAppId(GamePlatform platform) => platform switch
    {
        GamePlatform.PlayStation2 => "pcsx2",
        GamePlatform.GameCube or GamePlatform.Wii => "dolphin",
        GamePlatform.Nintendo3DS => "azahar",
        GamePlatform.PlayStation3 => "rpcs3",
        GamePlatform.PlayStationVita => "vita3k",
        GamePlatform.WiiU => "cemu",
        GamePlatform.Xbox360 => "xenia",
        GamePlatform.Xbox => "xemu",
        _ => "retroarch"
    };

    private static string GetStandaloneGameArguments(GamePlatform platform) => platform switch
    {
        GamePlatform.GameCube or GamePlatform.Wii => "-b -e",
        GamePlatform.PlayStation3 => "--no-gui --fullscreen",
        GamePlatform.WiiU => "-f -g",
        GamePlatform.Xbox => "-dvd_path",
        _ => ""
    };

    private static InstalledAppEntry ResolveStandalone(GameLibraryEntry game,
        IReadOnlyList<InstalledAppEntry> installedApps, string grevId, string emulatorAppId, string gameArgumentPrefix)
    {
        var installed = installedApps.FirstOrDefault(entry =>
            string.Equals(entry.Manifest.Definition.AppId, emulatorAppId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Manifest.OwnerGrevId, grevId, StringComparison.OrdinalIgnoreCase));
        if (installed is null)
            throw new InvalidOperationException($"{emulatorAppId} is not installed for this GrevID. Install it from Grev Store first.");
        if (!installed.AvailableToCurrentUser)
            throw new InvalidOperationException(installed.AvailabilityMessage ?? $"{emulatorAppId} is unavailable to this GrevID.");

        EnsureStandaloneReady(installed, emulatorAppId);

        var launch = installed.Manifest.Definition.Launch;
        var gameArgument = game.Platform == GamePlatform.PlayStationVita
            ? VitaGames.LaunchArguments(game.SourcePath, installed.DataRoot ?? installed.BinaryRoot)
            : QuoteArgument(game.SourcePath);
        var arguments = string.Join(" ", new[] { launch.Arguments, gameArgumentPrefix, gameArgument }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        var definition = installed.Manifest.Definition with
        {
            AppId = game.GameId,
            Name = game.DisplayName,
            Kind = AppKind.GameLauncher,
            Launch = launch with { Arguments = arguments, SingleInstance = false },
            Description = $"{GameLibraryService.GetPlatformDisplayName(game.Platform)} game launched through {installed.Manifest.Definition.Name}."
        };
        return new InstalledAppEntry(new InstalledAppManifest(definition, installed.Manifest.Version, game.AddedAtUtc, grevId),
            installed.BinaryRoot, installed.DataRoot, true, null);
    }

    private static void EnsureStandaloneReady(InstalledAppEntry installed, string emulatorAppId)
    {
        var readiness = StandaloneEmulatorReadiness.Inspect(
            emulatorAppId, installed.BinaryRoot, installed.DataRoot ?? installed.BinaryRoot);
        if (!readiness.IsReady) throw new InvalidOperationException(readiness.LaunchMessage);
    }

    // Without -c, RetroArch uses the settings beside its exe instead of the profile's own: no quick
    // resume, no BIOS folder, and saves where cloud saves and updates don't look.
    internal static string RetroArchArguments(string? config, string core, string gamePath, PlayTogether.RetroArchNetplay? online) =>
        $"{(config is null ? "" : $"-c {QuoteArgument(config)} ")}-L {QuoteArgument(core)} {(online is null ? "" : online.Arguments + " ")}-f {QuoteArgument(gamePath)}";

    private static InstalledAppEntry ResolveRetroArch(
        GameLibraryEntry game,
        IReadOnlyList<InstalledAppEntry> installedApps,
        string grevId,
        PlayTogether.RetroArchNetplay? online)
    {
        var retroArch = installedApps.FirstOrDefault(entry =>
            string.Equals(entry.Manifest.Definition.AppId, "retroarch", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Manifest.OwnerGrevId, grevId, StringComparison.OrdinalIgnoreCase));
        if (retroArch is null)
        {
            throw new InvalidOperationException(
                "RetroArch is not installed for this GrevID. Install RetroArch from Grev Store before opening this game.");
        }
        if (!retroArch.AvailableToCurrentUser)
        {
            throw new InvalidOperationException(
                retroArch.AvailabilityMessage ?? "RetroArch is installed but unavailable to this GrevID.");
        }

        var core = online?.CorePath ?? RetroArchCoreService.FindInstalledCore(
            retroArch.BinaryRoot, game.Platform, RetroArchCoreService.ReadSystemDirectory(retroArch.DataRoot));
        if (core is null)
        {
            throw new InvalidOperationException(
                $"No RetroArch core for {GameLibraryService.GetPlatformDisplayName(game.Platform)} could be installed. Check the internet connection and try again.");
        }

        var baseDefinition = retroArch.Manifest.Definition;
        var launch = baseDefinition.Launch;
        var definition = new AppDefinition(
            AppId: game.GameId,
            Name: game.DisplayName,
            Kind: AppKind.GameLauncher,
            InstallStrategy: InstallStrategy.GrevIdPortable,
            DataStrategy: DataStrategy.GrevId,
            Launch: new AppLaunchDefinition(
                Executable: launch.Executable,
                Arguments: RetroArchArguments(RetroArchSaveMigration.FindConfig(retroArch.DataRoot), core, game.SourcePath, online),
                WorkingDirectory: launch.WorkingDirectory,
                ProcessName: launch.ProcessName,
                SingleInstance: false,
                AdditionalProcessNames: launch.AdditionalProcessNames,
                TrackDescendantProcesses: launch.TrackDescendantProcesses,
                ForceKillEntireProcessTree: launch.ForceKillEntireProcessTree),
            SupportsController: true,
            Description: $"{GameLibraryService.GetPlatformDisplayName(game.Platform)} game launched through RetroArch.");
        return new InstalledAppEntry(
            new InstalledAppManifest(definition, retroArch.Manifest.Version, game.AddedAtUtc, grevId),
            retroArch.BinaryRoot,
            retroArch.DataRoot,
            true,
            null);
    }

    public static IReadOnlyList<string> GetPreferredRetroArchCores(GamePlatform platform) => platform switch
    {
        GamePlatform.Arcade => ["fbneo", "mame2003_plus", "mame"],
        GamePlatform.Atari2600 => ["stella2014", "stella"],
        GamePlatform.Atari5200 => ["a5200"],
        GamePlatform.Atari7800 => ["prosystem"],
        GamePlatform.AtariJaguar => ["virtualjaguar"],
        GamePlatform.AtariLynx => ["handy", "mednafen_lynx"],
        GamePlatform.NintendoEntertainmentSystem => ["mesen", "fceumm", "nestopia"],
        GamePlatform.SuperNintendo => ["snes9x", "mesen-s", "bsnes"],
        GamePlatform.Nintendo64 => ["mupen64plus_next", "parallel_n64"],
        GamePlatform.GameBoy or GamePlatform.GameBoyColor => ["gambatte", "sameboy", "mgba"],
        GamePlatform.GameBoyAdvance => ["mgba", "vba_next"],
        GamePlatform.NintendoDS => ["melonds", "desmume"],
        GamePlatform.Nintendo3DS => ["citra", "citra_canary"],
        GamePlatform.GameCube or GamePlatform.Wii => ["dolphin"],
        GamePlatform.SegaMasterSystem or GamePlatform.SegaGameGear => ["genesis_plus_gx", "picodrive"],
        GamePlatform.SegaGenesis => ["genesis_plus_gx", "picodrive"],
        GamePlatform.SegaCD => ["genesis_plus_gx", "picodrive"],
        GamePlatform.Sega32X => ["picodrive"],
        GamePlatform.SegaSaturn => ["mednafen_saturn", "kronos", "yabause"],
        GamePlatform.SegaDreamcast => ["flycast"],
        GamePlatform.PlayStation => ["swanstation", "mednafen_psx_hw", "mednafen_psx", "pcsx_rearmed"],
        GamePlatform.PlayStationPortable => ["ppsspp"],
        GamePlatform.PcEngine or GamePlatform.PcEngineCD => ["mednafen_pce_fast", "mednafen_pce"],
        GamePlatform.NeoGeoPocket => ["mednafen_ngp"],
        GamePlatform.WonderSwan => ["mednafen_wswan"],
        GamePlatform.Commodore64 => ["vice_x64sc", "vice_x64"],
        GamePlatform.CommodoreAmiga => ["puae"],
        _ => Array.Empty<string>()
    };

    private static InstalledAppEntry ResolvePlayStation2(
        GameLibraryEntry game,
        IReadOnlyList<InstalledAppEntry> installedApps,
        string grevId)
    {
        var pcsx2 = installedApps.FirstOrDefault(entry =>
            string.Equals(entry.Manifest.Definition.AppId, "pcsx2", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Manifest.OwnerGrevId, grevId, StringComparison.OrdinalIgnoreCase));

        if (pcsx2 is null)
        {
            throw new InvalidOperationException(
                "PCSX2 is not installed for this GrevID. Install PCSX2 from Grev Store before opening PlayStation 2 games.");
        }
        if (!pcsx2.AvailableToCurrentUser)
        {
            throw new InvalidOperationException(
                pcsx2.AvailabilityMessage ?? "PCSX2 is installed but is not currently available to this GrevID.");
        }

        var emulator = pcsx2.Manifest.Definition;
        var launch = emulator.Launch;
        var quotedGamePath = QuoteArgument(game.SourcePath);
        var definition = new AppDefinition(
            AppId: game.GameId,
            Name: game.DisplayName,
            Kind: AppKind.GameLauncher,
            InstallStrategy: InstallStrategy.GrevIdPortable,
            DataStrategy: DataStrategy.GrevId,
            Launch: new AppLaunchDefinition(
                Executable: launch.Executable,
                Arguments: $"-batch -fullscreen -bigpicture {quotedGamePath}",
                WorkingDirectory: launch.WorkingDirectory,
                ProcessName: launch.ProcessName,
                SingleInstance: false,
                AdditionalProcessNames: launch.AdditionalProcessNames,
                TrackDescendantProcesses: launch.TrackDescendantProcesses,
                ForceKillEntireProcessTree: launch.ForceKillEntireProcessTree),
            SupportsController: true,
            Description: $"{GameLibraryService.GetPlatformDisplayName(game.Platform)} game launched through PCSX2.");

        var manifest = new InstalledAppManifest(
            definition,
            pcsx2.Manifest.Version,
            game.AddedAtUtc,
            grevId);

        // The game is content owned by this GrevID, not another PCSX2 installation. Runtime launch
        // deliberately borrows the existing PCSX2 binary/data roots so portable.txt continues to
        // point PCSX2 at this same profile's BIOS, memory cards and emulator configuration.
        return new InstalledAppEntry(
            manifest,
            pcsx2.BinaryRoot,
            pcsx2.DataRoot,
            true,
            null);
    }

    private static string QuoteArgument(string value) =>
        $"\"{value.Replace("\"", "\\\"")}\"";
}

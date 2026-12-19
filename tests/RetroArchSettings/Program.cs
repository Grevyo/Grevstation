using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Grevstation.Apps;
using Grevstation.Games;
using Grevstation.Runtime;
using Grevstation.Storage;
using Grevstation.Store;
using Grevstation.Store.Installers;

var failures = 0;
void Check(bool condition, string name)
{
    Console.WriteLine((condition ? "ok   " : "FAIL ") + name);
    if (!condition) failures++;
}

var root = Path.Combine(Path.GetTempPath(), "GrevstationRetroArchTests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    if (args.Contains("--live")) await LiveAsync(Path.Combine(root, "Live"));
    else Offline();
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}
Console.WriteLine(failures == 0 ? "RetroArch settings, save move and PS Vita checks passed." : $"{failures} check(s) failed.");
return failures == 0 ? 0 : 1;

void Offline()
{
    RetroAchievements(Path.Combine(root, "Cheevos"));
    Check(GameLaunchResolver.RetroArchArguments(@"C:\data\retroarch.cfg", "core.dll", "game.sfc", null) ==
          "-c \"C:\\data\\retroarch.cfg\" -L \"core.dll\" -f \"game.sfc\"", "Games start with the profile's own settings");

    // --- Moving saves ---------------------------------------------------------------------------
    var binary = Path.Combine(root, "Apps", "retroarch");
    var data = Path.Combine(root, "AppData", "retroarch");
    var saves = Path.Combine(root, "Saves", "retroarch", "SaveRAM");
    var states = Path.Combine(root, "Saves", "retroarch", "States");
    var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    string Put(string folder, string name, string text, int day)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, old.AddDays(day));
        return path;
    }

    var onlyOld = Put(binary, @"saves\Snes9x\Quest.srm", "quest", 5);
    Put(binary, @"saves\Snes9x\Newer.srm", "newer-from-library", 9);
    Put(saves, @"Snes9x\Newer.srm", "older-in-profile", 2);
    Put(binary, @"saves\Snes9x\Older.srm", "older-from-library", 2);
    Put(saves, @"Snes9x\Older.srm", "newer-in-profile", 9);
    Put(states, @"Snes9x\Newer.state.auto", "stale-resume", 3);
    Put(states, @"Snes9x\Older.state.auto", "good-resume", 9);
    Put(binary, @"states\Snes9x\Quest.state1", "state", 5);
    Check(RetroArchSaveMigration.Run(binary, data) == 0 && !Directory.Exists(Path.Combine(saves, "Nothing")), "Nothing is touched before RetroArch is set up");

    Directory.CreateDirectory(data);
    string Escape(string path) => path.Replace("\\", "\\\\");
    File.WriteAllLines(Path.Combine(data, "retroarch.cfg"), [$"savefile_directory = \"{Escape(saves)}\"", $"savestate_directory = \"{Escape(states)}\""]);
    File.WriteAllLines(Path.Combine(binary, "retroarch.cfg"), ["savefile_directory = \":\\saves\"", "savestate_directory = \"default\""]);
    Check(RetroArchSaveMigration.Run(binary, data) == 3, "Three files are newer or missing, and are copied");
    string Read(string folder, string name) => File.ReadAllText(Path.Combine(folder, name));
    Check(Read(saves, @"Snes9x\Quest.srm") == "quest" && File.GetLastWriteTimeUtc(Path.Combine(saves, @"Snes9x\Quest.srm")) == old.AddDays(5), "A save moves with its date");
    Check(File.Exists(onlyOld), "The original is kept");
    Check(Read(saves, @"Snes9x\Newer.srm") == "newer-from-library" && Read(saves, @"Snes9x\Newer.srm.before-move") == "older-in-profile", "The newer save wins and the older one is kept");
    Check(Read(saves, @"Snes9x\Older.srm") == "newer-in-profile", "A newer save in the profile is never replaced");
    Check(!File.Exists(Path.Combine(states, @"Snes9x\Newer.state.auto")) && Read(states, @"Snes9x\Newer.state.auto.before-move") == "stale-resume", "An older resume point can't undo a newer save");
    Check(Read(states, @"Snes9x\Older.state.auto") == "good-resume" && Read(states, @"Snes9x\Quest.state1") == "state", "Other save states are left or copied as they are");
    Put(binary, @"saves\Snes9x\Quest.srm", "changed", 30);
    Check(RetroArchSaveMigration.Run(binary, data) == 0 && Read(saves, @"Snes9x\Quest.srm") == "quest", "It only happens once");

    // --- PS Vita --------------------------------------------------------------------------------
    var vita = Path.Combine(root, "AppData", "vita3k");
    var boot = Path.Combine(vita, "ux0", "app", "PCSE00123", "eboot.bin");
    Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(boot)!, "sce_sys"));
    File.WriteAllBytes(boot, new byte[16]);
    File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(boot)!, "sce_sys", "param.sfo"), Sfo("TITLE", "Example Adventure\0"));
    Directory.CreateDirectory(Path.Combine(vita, "ux0", "app", "NPXS10007"));
    File.WriteAllBytes(Path.Combine(vita, "ux0", "app", "NPXS10007", "eboot.bin"), new byte[16]);
    var installed = VitaGames.FindInstalled(vita, []);
    Check(installed is [{ SuggestedName: "Example Adventure", Platform: GamePlatform.PlayStationVita }], "Games installed in Vita3K are found by name, without Sony's system apps");
    Check(VitaGames.LaunchArguments(boot, vita) == "--fullscreen --frontend sdl --installed-path PCSE00123", "An installed Vita game starts directly");
    Check(!VitaGames.IsInstalledBoot(Path.Combine(root, "eboot.bin")) && !VitaGames.IsInstalledBoot(@"C:\x\ux0\app\A B"" --x\eboot.bin"), "Only Vita3K's own folder layout counts");
    Check(GameLaunchResolver.GetHostAppId(GamePlatform.PlayStationVita) == "vita3k", "Vita games belong to Vita3K");

    var package = Path.Combine(root, "Example Puzzle.vpk");
    using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        foreach (var (name, bytes) in new[] { ("sce_sys/param.sfo", Sfo("TITLE_ID", "PCSB00456\0")), ("eboot.bin", new byte[8]), ("data/last.bin", new byte[8]) })
            using (var stream = zip.CreateEntry(name).Open()) stream.Write(bytes);
    Check(VitaGames.LaunchArguments(package, vita) == $"--fullscreen --frontend sdl \"{package}\"", "A .vpk is installed by its first start");
    var target = Path.Combine(vita, "ux0", "app", "PCSB00456");
    Directory.CreateDirectory(Path.Combine(target, "data"));
    File.WriteAllBytes(Path.Combine(target, "eboot.bin"), new byte[8]);
    Check(VitaGames.LaunchArguments(package, vita).EndsWith(".vpk\"", StringComparison.Ordinal), "A half-finished install is done again");
    File.WriteAllBytes(Path.Combine(target, "data", "last.bin"), new byte[8]);
    Check(VitaGames.LaunchArguments(package, vita).EndsWith("--installed-path PCSB00456", StringComparison.Ordinal), "After that it starts directly");
    var entry = new GameLibraryEntry("game.x", "Example Puzzle", GamePlatform.PlayStationVita, package, DateTimeOffset.UtcNow);
    Check(VitaGames.FindInstalled(vita, [entry]).Count == 1, "A .vpk already in the library doesn't get a second tile");
    var broken = Path.Combine(root, "broken.vpk");
    File.WriteAllText(broken, "not a zip");
    try { VitaGames.LaunchArguments(broken, vita); Check(false, "A damaged .vpk is refused"); }
    catch (InvalidOperationException) { Check(true, "A damaged .vpk is refused"); }
}

// Installs the real RetroArch the way Grev Store does, then plays a tiny homemade NES game that adds
// one to its battery save each time it starts. Run on CI: it downloads RetroArch and a core.
async Task LiveAsync(string home)
{
    const string grevId = "GTESTLIVE001";
    var paths = new AppPaths(home);
    paths.EnsureProfileLayout(grevId);
    var apps = new InstalledAppService(paths, new AppPathResolver(paths), new AppCatalogService(paths));
    var package = new GrevStoreCatalogService().Find("retroarch")!;
    await new RetroArchInstallerService(paths, apps, new MachineDefaultsService(paths)).InstallAsync(package, grevId);
    var retroArch = (await apps.GetInstalledForUserAsync(grevId)).Single(app => app.Manifest.Definition.AppId == "retroarch");
    var config = Path.Combine(retroArch.DataRoot!, "retroarch.cfg");
    // A build server has no screen, sound or pad.
    string[] headless = ["video_driver = \"null\"", "audio_driver = \"null\"", "input_driver = \"null\"", "input_joypad_driver = \"null\"", "menu_driver = \"null\"", "pause_nonactive = \"false\""];
    File.AppendAllLines(config, headless);
    File.WriteAllLines(Path.Combine(retroArch.BinaryRoot, "retroarch.cfg"), headless);

    var rom = Path.Combine(home, "Counter.nes");
    File.WriteAllBytes(rom, CounterGame());
    var core = await new RetroArchCoreService().EnsureCoreAsync(retroArch.BinaryRoot, GamePlatform.NintendoEntertainmentSystem);
    Check(core is not null, "A core was downloaded: " + core);
    var game = new GameLibraryEntry("game.live", "Counter", GamePlatform.NintendoEntertainmentSystem, rom, DateTimeOffset.UtcNow);

    async Task PlayAsync(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(retroArch.BinaryRoot, "retroarch.exe"), arguments + " --max-frames=120")
            { WorkingDirectory = retroArch.BinaryRoot, UseShellExecute = false })!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(true); Check(false, "RetroArch closed by itself"); }
    }
    string[] Saves(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "Counter.s*", SearchOption.AllDirectories).Where(path => !path.Contains(".state")).ToArray()
        : [];
    var beside = Path.Combine(retroArch.BinaryRoot, "saves");
    var profile = Path.Combine(paths.GetProfileSaves(grevId), "retroarch");

    await PlayAsync(GameLaunchResolver.RetroArchArguments(null, core!, rom, null));
    Check(Saves(beside).Length == 1 && Saves(profile).Length == 0, "As 0.26.0 started games, RetroArch saved beside its exe and not in the profile");
    Check(Saves(beside) is [var first] && File.ReadAllBytes(first)[0] == 1, "The game counted its first start");

    Check(RetroArchSaveMigration.Run(retroArch.BinaryRoot, retroArch.DataRoot) >= 1, "The earlier save is copied into the profile");
    var launch = new AppLaunchResolver().Resolve(new GameLaunchResolver().Resolve(game, [retroArch], grevId), grevId);
    await PlayAsync(launch.Arguments);
    Check(Saves(profile) is [var moved] && File.ReadAllBytes(moved)[0] == 2, "The game carried on from the earlier save, and saved in the profile");
    Check(File.ReadAllBytes(Saves(beside)[0])[0] == 1, "The original save was left alone");
    Check(Directory.GetFiles(profile, "Counter.state.auto", SearchOption.AllDirectories).Length == 1, "Quick resume saved where the player was");
    await PlayAsync(launch.Arguments);
    Check(File.ReadAllBytes(Saves(profile)[0])[0] == 2, "Quick resume carried on instead of starting again");
    foreach (var file in Directory.GetFiles(home, "Counter.*", SearchOption.AllDirectories)) Console.WriteLine("     " + Path.GetRelativePath(home, file));
}

static byte[] CounterGame()
{
    var rom = new byte[16 + 16384 + 8192];
    "NES\u001a"u8.CopyTo(rom);
    rom[4] = 1; rom[5] = 1; rom[6] = 0x02; // one program bank, one picture bank, battery save
    // SEI; LDA $6000; CLC; ADC #1; STA $6000; loop: JMP loop
    new byte[] { 0x78, 0xAD, 0x00, 0x60, 0x18, 0x69, 0x01, 0x8D, 0x00, 0x60, 0x4C, 0x0A, 0xC0 }.CopyTo(rom, 16);
    foreach (var vector in new[] { 0x3FFA, 0x3FFC, 0x3FFE }) { rom[16 + vector] = 0x00; rom[16 + vector + 1] = 0xC0; }
    return rom;
}

static byte[] Sfo(string key, string value)
{
    var keyBytes = Encoding.ASCII.GetBytes(key + "\0");
    var valueBytes = Encoding.UTF8.GetBytes(value);
    var dataTable = (36 + keyBytes.Length + 3) / 4 * 4;
    var sfo = new byte[dataTable + valueBytes.Length];
    new byte[] { 0, (byte)'P', (byte)'S', (byte)'F', 1, 1, 0, 0 }.CopyTo(sfo, 0);
    BitConverter.GetBytes(36).CopyTo(sfo, 8);
    BitConverter.GetBytes(dataTable).CopyTo(sfo, 12);
    BitConverter.GetBytes(1).CopyTo(sfo, 16);
    BitConverter.GetBytes((ushort)0x0204).CopyTo(sfo, 22);
    BitConverter.GetBytes(valueBytes.Length).CopyTo(sfo, 24);
    BitConverter.GetBytes(valueBytes.Length).CopyTo(sfo, 28);
    keyBytes.CopyTo(sfo, 36);
    valueBytes.CopyTo(sfo, dataTable);
    return sfo;
}

// RetroAchievements: the username lives on this PC per GrevID and reaches that profile's RetroArch
// config, with achievements on; a new account drops the old token; nothing saved leaves RetroArch alone.
void RetroAchievements(string cheevosRoot)
{
    var paths = new AppPaths(cheevosRoot);
    var setup = new RetroAchievementsSetup(paths);
    var config = setup.GetRetroArchConfigPath("GRAPlayer1");
    Directory.CreateDirectory(Path.GetDirectoryName(config)!);
    File.WriteAllLines(config, ["video_fullscreen = \"true\"", "cheevos_enable = \"false\"", "cheevos_username = \"someone\"", "cheevos_token = \"oldtoken\""]);
    var before = File.ReadAllText(config);
    setup.ApplyBeforeLaunch("GRAPlayer1", config);
    Check(File.ReadAllText(config) == before, "With no username saved, RetroArch's own achievement settings are left alone");

    Check(setup.GetStatus("GRAPlayer1") is { Username: null, RetroArchInstalled: true, SignedIn: false }, "Status reads RetroArch as installed and not set up");
    setup.SetUsername("GRAPlayer1", "Grev_Player");
    var text = File.ReadAllText(config);
    Check(text.Contains("cheevos_enable = \"true\"") && text.Contains("cheevos_username = \"Grev_Player\"") && text.Contains("cheevos_token = \"\"") && text.Contains("video_fullscreen = \"true\""),
        "Saving a username switches achievements on for it, clears the other account's token and keeps other settings");
    Check(setup.GetUsername("GRAPlayer1") == "Grev_Player" && setup.GetUsername("GRAPlayer2") is null, "The username is kept per GrevID");

    File.WriteAllText(config, File.ReadAllText(config).Replace("cheevos_token = \"\"", "cheevos_token = \"signedin\""));
    Check(setup.GetStatus("GRAPlayer1").SignedIn, "A token for the same username counts as signed in");
    setup.ApplyBeforeLaunch("GRAPlayer1", config);
    Check(File.ReadAllText(config).Contains("cheevos_token = \"signedin\""), "Launching keeps the sign-in token for the same account");

    var threw = false;
    try { setup.SetUsername("GRAPlayer1", "bad name!"); } catch (InvalidOperationException) { threw = true; }
    Check(threw && setup.GetUsername("GRAPlayer1") == "Grev_Player", "An invalid username is refused and the old one kept");

    setup.SetUsername("GRAPlayer1", null);
    text = File.ReadAllText(config);
    Check(setup.GetUsername("GRAPlayer1") is null && text.Contains("cheevos_enable = \"false\"") && text.Contains("cheevos_token = \"\""),
        "Removing the username switches achievements off and signs RetroArch out");
}

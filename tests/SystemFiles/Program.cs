using System.IO;
using System.Text;
using Grevstation.Store.SystemFiles;

var failures = 0;
void Check(bool condition, string name)
{
    if (condition) return;
    failures++;
    Console.Error.WriteLine("FAIL: " + name);
}

var root = Path.Combine(Path.GetTempPath(), "GrevstationSystemFilesTest", Guid.NewGuid().ToString("N"));
var bios = Path.Combine(root, "BIOS");
var downloads = Path.Combine(root, "Downloads");
var usb = Path.Combine(downloads, "usb", "ps2");
Directory.CreateDirectory(bios);
Directory.CreateDirectory(usb);

string Write(string folder, string name, byte[] bytes) { var path = Path.Combine(folder, name); File.WriteAllBytes(path, bytes); return path; }
byte[] Ps2Bios()
{
    var data = new byte[4 * 1024 * 1024];
    Encoding.ASCII.GetBytes("RESET\0").CopyTo(data, 0);
    Encoding.ASCII.GetBytes("ROMDIR\0\0\0\0ROMVER").CopyTo(data, 0x30);
    return data;
}
byte[] Pup() { var data = new byte[4096]; Encoding.ASCII.GetBytes("SCEUF").CopyTo(data, 0); return data; }

try
{
    // ---- Identification ----
    var ps2 = Write(usb, "scph39001.bin", Ps2Bios());
    var notPs2 = Write(downloads, "random.bin", new byte[4 * 1024 * 1024]);
    var ps3 = Write(downloads, "PS3UPDAT.PUP", Pup());
    var fakePup = Write(downloads, "PSVUPDAT.PUP", new byte[4096]);
    var mcpx = Write(downloads, "mcpx_1.0.bin", new byte[512]);
    var flash = Write(downloads, "Complex_4627.bin", new byte[256 * 1024]);
    var hdd = Write(downloads, "xbox_hdd.qcow2", new byte[1024]);
    var keys = Path.Combine(downloads, "keys.txt");
    File.WriteAllText(keys, "# Wii U common key\n0123456789abcdef0123456789abcdef\n");
    var notKeys = Path.Combine(root, "keys.txt");
    File.WriteAllText(notKeys, "my house keys are on the hook");

    Check(SystemFileIdentifier.Identify(ps2) == SystemFileKind.PlayStation2Bios, "PS2 BIOS recognised by its ROM directory");
    Check(SystemFileIdentifier.Identify(notPs2) is null, "A 4 MB file without RESET/ROMVER is not a BIOS");
    Check(SystemFileIdentifier.Identify(ps3) == SystemFileKind.PlayStation3Firmware, "PS3 firmware recognised");
    Check(SystemFileIdentifier.Identify(fakePup) is null, "A .PUP without Sony's header is ignored");
    Check(SystemFileIdentifier.Identify(mcpx) == SystemFileKind.XboxBootRom, "MCPX boot ROM recognised");
    Check(SystemFileIdentifier.Identify(flash) == SystemFileKind.XboxFlashRom, "Xbox flash recognised");
    Check(SystemFileIdentifier.Identify(hdd) == SystemFileKind.XboxHardDisk, "Xbox HDD recognised");
    Check(SystemFileIdentifier.Identify(keys) == SystemFileKind.WiiUKeys, "Wii U keys recognised");
    Check(SystemFileIdentifier.Identify(notKeys) is null, "A random keys.txt is ignored");

    // ---- Collecting from Downloads / USB into the BIOS folder ----
    var report = SystemFilesService.Collect(bios, [downloads], null, CancellationToken.None);
    Check(File.Exists(Path.Combine(bios, "scph39001.bin")), "PS2 BIOS copied from a nested USB-style folder");
    Check(File.Exists(Path.Combine(bios, "PS3UPDAT.PUP")), "PS3 firmware copied");
    Check(!File.Exists(Path.Combine(bios, "random.bin")), "Unrecognised files are not copied");
    Check(report.Copied.Count == 6, $"Six files copied (got {report.Copied.Count}: {string.Join(", ", report.Copied)})");
    var again = SystemFilesService.Collect(bios, [downloads], null, CancellationToken.None);
    Check(again.Copied.Count == 0, "A second scan copies nothing again");
    var onlyPs2 = SystemFilesService.Collect(Path.Combine(root, "BIOS2"), [downloads], [SystemFileKind.PlayStation2Bios], CancellationToken.None);
    Check(onlyPs2.Copied.Count == 1, "A scan for one kind copies only that kind");

    // ---- PCSX2: BIOS selected in PCSX2.ini without touching anything else ----
    // PCSX2 2.x keeps its settings in <data root>\inis\PCSX2.ini, never in the data root itself.
    var pcsx2Data = Path.Combine(root, "pcsx2");
    var ini = Grevstation.Store.Installers.PCSX2InstallerService.ConfigPath(pcsx2Data);
    Check(ini == Path.Combine(pcsx2Data, "inis", "PCSX2.ini"), "PCSX2 settings live in the inis folder: " + ini);
    Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
    // A stray file where older Grevstation versions looked must not be mistaken for PCSX2's.
    File.WriteAllLines(Path.Combine(pcsx2Data, "PCSX2.ini"), ["[Filenames]", "BIOS = stale.bin"]);
    File.WriteAllLines(ini, ["[UI]", "StartFullscreen = true", "", "[Filenames]", "BIOS = ", "", "[Pad1]", "Type = DualShock2"]);
    Check(SystemFilesService.PreparePcsx2(pcsx2Data, bios) is null, "PCSX2 ready once a BIOS is present");
    var text = File.ReadAllText(ini);
    Check(text.Contains("BIOS = scph39001.bin"), "PCSX2 BIOS file selected: " + text);
    Check(text.Contains($"Bios = {bios}"), "PCSX2 BIOS folder set");
    Check(text.Contains("StartFullscreen = true") && text.Contains("Type = DualShock2"), "Other PCSX2 settings kept");
    Check(File.ReadAllText(Path.Combine(pcsx2Data, "PCSX2.ini")).Contains("stale.bin"), "The stray root PCSX2.ini is left alone and unused");
    File.WriteAllLines(ini, ["[Filenames]", "BIOS = scph39001.bin"]);
    Write(bios, "scph70012.bin", Ps2Bios());
    SystemFilesService.PreparePcsx2(pcsx2Data, bios);
    Check(File.ReadAllText(ini).Contains("BIOS = scph39001.bin"), "A BIOS the player chose is never replaced");
    Check(SystemFilesService.PreparePcsx2(Path.Combine(root, "fresh-pcsx2"), Path.Combine(root, "empty")) is { } missing && missing.Contains("PlayStation 2 you own"),
        "No BIOS: a clear message instead of PCSX2's error screen");
    Check(Path.GetFileName(SystemFilesService.PreferredBios(["C:/b/scph10000.bin", "C:/b/scph39001.bin", "C:/b/scph70012.bin"])) == "scph39001.bin",
        "Prefers a USA BIOS");

    // A player who pointed PCSX2 at their own BIOS folder keeps it, even with Grevstation's folder empty.
    var ownBiosFolder = Path.Combine(root, "MyOwnBios");
    Directory.CreateDirectory(ownBiosFolder);
    Write(ownBiosFolder, "scph50003.bin", Ps2Bios());
    File.WriteAllLines(ini, ["[Folders]", $"Bios = {ownBiosFolder}", "[Filenames]", "BIOS = scph50003.bin"]);
    Check(SystemFilesService.PreparePcsx2(pcsx2Data, Path.Combine(root, "empty-grev-bios")) is null, "Own working BIOS setup counts as ready");
    Check(File.ReadAllText(ini).Contains($"Bios = {ownBiosFolder}"), "Own BIOS folder is not replaced");

    // PCSX2's shutdown question is switched off once; a player's later choice stands.
    var confirmData = Path.Combine(root, "pcsx2-confirm");
    Directory.CreateDirectory(confirmData);
    var confirmIni = Path.Combine(confirmData, "PCSX2.ini");
    File.WriteAllLines(confirmIni, ["[UI]", "ConfirmShutdown = true", "StartFullscreen = true"]);
    SystemFilesService.DisableShutdownConfirmationOnce(confirmData, confirmIni);
    Check(File.ReadAllText(confirmIni).Contains("ConfirmShutdown = false") && File.ReadAllText(confirmIni).Contains("StartFullscreen = true"),
        "PCSX2 shutdown confirmation off, other settings kept");
    File.WriteAllLines(confirmIni, ["[UI]", "ConfirmShutdown = true"]);
    SystemFilesService.DisableShutdownConfirmationOnce(confirmData, confirmIni);
    Check(File.ReadAllText(confirmIni).Contains("ConfirmShutdown = true"), "Turned back on by the player: left on");

    // ---- xemu: [sys.files] filled in with the real key names ----
    var xemuRoot = Path.Combine(root, "xemu");
    Directory.CreateDirectory(xemuRoot);
    File.WriteAllLines(Path.Combine(xemuRoot, "xemu.toml"), ["[display.window]", "fullscreen_on_startup = true"]);
    Check(SystemFilesService.PrepareXemu(xemuRoot, bios) is null, "xemu ready with boot ROM, flash and HDD");
    var toml = File.ReadAllText(Path.Combine(xemuRoot, "xemu.toml"));
    Check(toml.Contains("[sys.files]") && toml.Contains("bootrom_path = '") && toml.Contains("flashrom_path = '") && toml.Contains("hdd_path = '"),
        "xemu.toml uses bootrom_path / flashrom_path / hdd_path: " + toml);
    Check(toml.Contains("fullscreen_on_startup = true"), "Other xemu settings kept");
    Check(Grevstation.Store.StandaloneEmulatorReadiness.Inspect("xemu", xemuRoot, xemuRoot, bios).IsReady,
        "Readiness agrees once xemu.toml has hdd_path (was checking a key xemu doesn't use)");

    // ---- RetroArch BIOS: exact names, real sizes, Dreamcast into dc\ ----
    var retro = Path.Combine(root, "retro-downloads");
    Directory.CreateDirectory(retro);
    var ps1 = Write(retro, "SCPH5501.BIN", new byte[512 * 1024]);
    var wrongSize = Write(retro, "scph1001.bin", new byte[1000]);
    var dcBoot = Write(retro, "dc_boot.bin", new byte[2 * 1024 * 1024]);
    Check(SystemFileIdentifier.Identify(ps1) == SystemFileKind.RetroArchBios, "PS1 BIOS recognised (any case)");
    Check(SystemFileIdentifier.Identify(wrongSize) is null, "A BIOS name with the wrong size is ignored");
    var retroBios = Path.Combine(root, "retro-bios");
    SystemFilesService.Collect(retroBios, [retro], null, CancellationToken.None);
    Check(File.Exists(Path.Combine(retroBios, "scph5501.bin")), "PS1 BIOS copied under the exact name cores look for");
    Check(File.Exists(Path.Combine(retroBios, "dc", "dc_boot.bin")), "Dreamcast BIOS copied into dc\\");
    Check(SystemFilesService.FindInBios(retroBios, SystemFileKind.RetroArchBios).Count == 2, "Both retro BIOS files listed");

    // ---- Core order: BIOS-free cores first when no BIOS ----
    var empty = Path.Combine(root, "no-bios");
    Directory.CreateDirectory(empty);
    Check(Grevstation.Games.RetroArchCoreService.PreferredCores(Grevstation.Games.GamePlatform.PlayStation, empty)[0] == "pcsx_rearmed",
        "No PS1 BIOS: PCSX ReARMed (built-in BIOS) first");
    Check(Grevstation.Games.RetroArchCoreService.PreferredCores(Grevstation.Games.GamePlatform.PlayStation, retroBios)[0] == "swanstation",
        "PS1 BIOS present: SwanStation first");
    Check(Grevstation.Games.RetroArchCoreService.PreferredCores(Grevstation.Games.GamePlatform.SegaSaturn, empty)[0] == "yabause",
        "No Saturn BIOS: Yabause first");
    Check(Grevstation.Games.RetroArchCoreService.PreferredCores(Grevstation.Games.GamePlatform.SuperNintendo, empty)[0] == "snes9x",
        "Systems without a BIOS keep their order");
    var cfgDir = Path.Combine(root, "ra-data");
    Directory.CreateDirectory(cfgDir);
    File.WriteAllText(Path.Combine(cfgDir, "retroarch.cfg"), "video_fullscreen = \"true\"\nsystem_directory = \"D:\\\\Grev\\\\BIOS\"\n");
    Check(Grevstation.Games.RetroArchCoreService.ReadSystemDirectory(cfgDir) == @"D:\Grev\BIOS",
        "system_directory read from retroarch.cfg: " + Grevstation.Games.RetroArchCoreService.ReadSystemDirectory(cfgDir));

    // ---- PS3 folder dumps: one game named from PARAM.SFO, no junk .self entries ----
    var ps3Games = Path.Combine(root, "Games", "PS3");
    var dump = Path.Combine(ps3Games, "BLUS30001 Folder Name");
    Directory.CreateDirectory(Path.Combine(dump, "PS3_GAME", "USRDIR"));
    File.WriteAllBytes(Path.Combine(dump, "PS3_GAME", "USRDIR", "EBOOT.BIN"), new byte[64]);
    File.WriteAllBytes(Path.Combine(dump, "PS3_GAME", "USRDIR", "module.self"), new byte[64]);
    File.WriteAllBytes(Path.Combine(dump, "PS3_GAME", "PARAM.SFO"), BuildSfo("TITLE", "Example Game\0"));
    var scan = await new Grevstation.Games.GameScanService().ScanAsync(Path.Combine(root, "Games"), []);
    Check(scan.Candidates.Count == 1, $"One PS3 game found, no .self junk (got {scan.Candidates.Count})");
    Check(scan.Candidates.Count == 1 && scan.Candidates[0].SuggestedName == "Example Game" &&
          scan.Candidates[0].Platform == Grevstation.Games.GamePlatform.PlayStation3,
        "PS3 game named from PARAM.SFO: " + string.Join(", ", scan.Candidates.Select(c => c.SuggestedName)));
    Check(Grevstation.Games.GameLibraryService.IsPlayStation3FolderBoot(Path.Combine(dump, "PS3_GAME", "USRDIR", "EBOOT.BIN")),
        "EBOOT.BIN in PS3_GAME\\USRDIR accepted");
    Check(!Grevstation.Games.GameLibraryService.IsPlayStation3FolderBoot(Path.Combine(root, "EBOOT.BIN")),
        "A loose EBOOT.BIN is not a PS3 game");

    var x360 = Path.Combine(root, "Games360", "Xbox 360", "Example Racer");
    Directory.CreateDirectory(x360);
    File.WriteAllBytes(Path.Combine(x360, "default.xex"), new byte[64]);
    var x360Scan = await new Grevstation.Games.GameScanService().ScanAsync(Path.Combine(root, "Games360"), []);
    Check(x360Scan.Candidates.Count == 1 && x360Scan.Candidates[0].SuggestedName == "Example Racer",
        "default.xex named after its folder: " + string.Join(", ", x360Scan.Candidates.Select(c => c.SuggestedName)));

    // ---- Automatic game adding: only certain consoles, never a removed game again ----
    var autoRoot = Path.Combine(root, "AutoGames");
    Directory.CreateDirectory(Path.Combine(autoRoot, "SNES"));
    Directory.CreateDirectory(Path.Combine(autoRoot, "Mixed"));
    File.WriteAllBytes(Path.Combine(autoRoot, "SNES", "Example Quest.sfc"), new byte[64]);
    File.WriteAllBytes(Path.Combine(autoRoot, "Mixed", "Pocket Thing.gba"), new byte[64]);
    File.WriteAllBytes(Path.Combine(autoRoot, "Mixed", "Unknown Disc.iso"), new byte[64]);
    var autoReport = await new Grevstation.Games.GameScanService().ScanAsync(autoRoot, []);
    var picked = Grevstation.Games.GameAutoAddService.PickNew(autoReport, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    Check(picked.Count == 2 && picked.All(c => c.Confidence != Grevstation.Games.GameScanConfidence.Ambiguous),
        "Auto-add takes the SNES and GBA games but not the ambiguous .iso: " + string.Join(", ", picked.Select(c => c.SuggestedName)));
    var removedBefore = new HashSet<string>([Grevstation.Games.GameAutoAddService.Normalize(Path.Combine(autoRoot, "SNES", "Example Quest.sfc"))], StringComparer.OrdinalIgnoreCase);
    Check(Grevstation.Games.GameAutoAddService.PickNew(autoReport, removedBefore).Count == 1, "A game added once (then removed) is never added again");
    var autoPaths = new Grevstation.Storage.AppPaths(Path.Combine(root, "AppRoot"));
    var autoService = new Grevstation.Games.GameAutoAddService(autoPaths);
    Check(autoService.IsEnabled, "Automatic adding starts on");
    autoService.SetEnabled(false);
    Check(!autoService.IsEnabled, "Automatic adding can be switched off");
    autoService.SetEnabled(true);
    Check(autoService.IsEnabled, "and back on");
    await autoService.RememberAsync("GTESTAUTO", [Path.Combine(autoRoot, "SNES", "Example Quest.sfc")]);
    Check((await autoService.GetAddedBeforeAsync("GTESTAUTO")).Count == 1, "Added paths are remembered per profile");

    // ---- RetroArch quick resume: on once, then the player's choice stands ----
    var raCfg = Path.Combine(root, "ra-quick", "retroarch.cfg");
    Directory.CreateDirectory(Path.GetDirectoryName(raCfg)!);
    File.WriteAllLines(raCfg, ["video_fullscreen = \"true\"", "savestate_auto_save = \"false\"", "savestate_auto_load = \"false\""]);
    Grevstation.Store.Installers.RetroArchInstallerService.ApplyQuickResumeOnce(raCfg);
    var raText = File.ReadAllText(raCfg);
    Check(raText.Contains("savestate_auto_save = \"true\"") && raText.Contains("savestate_auto_load = \"true\"") && raText.Contains("video_fullscreen"),
        "Quick resume switched on for an existing profile: " + raText);
    File.WriteAllLines(raCfg, ["savestate_auto_save = \"false\"", "savestate_auto_load = \"false\""]);
    Grevstation.Store.Installers.RetroArchInstallerService.ApplyQuickResumeOnce(raCfg);
    Check(File.ReadAllText(raCfg).Contains("savestate_auto_save = \"false\""), "Turned off later by the player: left off");

    // ---- Crash restart: restart, but never loop ----
    var t0 = DateTimeOffset.Parse("2026-12-16T12:00:00Z");
    var first = Grevstation.SystemServices.CrashRestartPolicy.Decide([], t0);
    Check(first.Restart, "First crash restarts");
    var third = Grevstation.SystemServices.CrashRestartPolicy.Decide([t0, t0.AddMinutes(1)], t0.AddMinutes(2));
    Check(third.Restart, "Third crash in 10 minutes still restarts");
    var fourth = Grevstation.SystemServices.CrashRestartPolicy.Decide(third.History, t0.AddMinutes(3));
    Check(!fourth.Restart, "Fourth crash in 10 minutes stops the loop");
    var later = Grevstation.SystemServices.CrashRestartPolicy.Decide(fourth.History, t0.AddMinutes(30));
    Check(later.Restart && later.History.Count == 1, "Old crashes age out");

    // ---- Kinds per emulator ----
    Check(SystemFilesService.KindsFor("pcsx2").Contains(SystemFileKind.PlayStation2Bios), "PCSX2 uses a PS2 BIOS");
    Check(SystemFilesService.KindsFor("dolphin").Count == 0, "Dolphin needs nothing");
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}

static byte[] BuildSfo(string key, string value)
{
    // PSF header, one index entry, key table, data table.
    var keyBytes = Encoding.ASCII.GetBytes(key + "\0");
    var valueBytes = Encoding.UTF8.GetBytes(value);
    var keyTable = 20 + 16;
    var dataTable = keyTable + keyBytes.Length + (4 - (keyTable + keyBytes.Length) % 4) % 4;
    var data = new byte[dataTable + valueBytes.Length];
    new byte[] { 0, (byte)'P', (byte)'S', (byte)'F', 1, 1, 0, 0 }.CopyTo(data, 0);
    BitConverter.GetBytes(keyTable).CopyTo(data, 8);
    BitConverter.GetBytes(dataTable).CopyTo(data, 12);
    BitConverter.GetBytes(1).CopyTo(data, 16);
    BitConverter.GetBytes((ushort)0).CopyTo(data, 20);
    BitConverter.GetBytes((ushort)0x0204).CopyTo(data, 22);
    BitConverter.GetBytes(valueBytes.Length).CopyTo(data, 24);
    BitConverter.GetBytes(valueBytes.Length).CopyTo(data, 28);
    BitConverter.GetBytes(0).CopyTo(data, 32);
    keyBytes.CopyTo(data, keyTable);
    valueBytes.CopyTo(data, dataTable);
    return data;
}

if (failures > 0) { Console.Error.WriteLine($"{failures} system file check(s) failed."); return 1; }
Console.WriteLine("System file tests passed: PS2 BIOS / PUP / Xbox / key recognition, collection from Downloads and USB, PCSX2 BIOS selection, xemu sys.files, and readiness.");
return 0;

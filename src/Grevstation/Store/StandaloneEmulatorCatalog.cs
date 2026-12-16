using System.Text;
using Grevstation.Apps;
using Grevstation.Input;
using Grevstation.Presentation;
using Grevstation.Store.Installers;

namespace Grevstation.Store;

public static class StandaloneEmulatorCatalog
{
    public static readonly IReadOnlyList<StandaloneEmulatorPackageSpec> Specs =
    [
        Spec("dolphin", "Dolphin", "2609b", "https://dl.dolphin-emu.org/releases/2609b/dolphin-2609b-x64.7z",
            "dolphin-2609b-x64.7z", "926eb7594d885b4fba8fd9807058d90618efab4b3d75d1ef297022ba14925133", "Dolphin.exe", "--user \"{DataRoot}\"", ["User"]),
        Spec("azahar", "Azahar", "2127.1.1", "https://github.com/azahar-emu/azahar/releases/download/2127.1.1/azahar-windows-msvc-2127.1.1.zip",
            "azahar-windows-msvc-2127.1.1.zip", "8112649fa70d582d3df3659991b369b50278c37782cd2881d52cc462fbad22d1", "azahar.exe", "", ["user"]),
        Spec("rpcs3", "RPCS3", "0.0.44-20772", "https://github.com/RPCS3/rpcs3-binaries-win/releases/download/build-5a56107830e2331ec1907661adea9be0ec016ac5/rpcs3-v0.0.44-20772-5a561078_win64_msvc.7z",
            "rpcs3-v0.0.44-20772-win64.7z", "ecfab946d7f37dd28d35374658b454f13685d1d96af950c6a821ed699e5309db", "rpcs3.exe", "", ["config", "dev_hdd0", "dev_hdd1", "games.yml", "GuiConfigs"]),
        Spec("cemu", "Cemu", "2.6", "https://github.com/cemu-project/Cemu/releases/download/v2.6/cemu-2.6-windows-x64.zip",
            "cemu-2.6-windows-x64.zip", "a6bcc2bc42a362d10213819948f3152fae7d47f70067f25939b51d3ddcfb0896", "Cemu.exe", "", ["settings.xml", "mlc01", "controllerProfiles", "graphicPacks"]),
        Spec("xenia", "Xenia Canary", "ff7fc3b", "https://github.com/xenia-canary/xenia-canary/releases/download/ff7fc3b/xenia_canary_windows.7z",
            "xenia_canary_windows.7z", "7ea10e1019cc10a15853b682a8fca7e95ab5510a9210c1e821e0eee7e45aaddc", "xenia_canary.exe", "", ["content", "xenia-canary.config.toml"]),
        Spec("xemu", "xemu", "0.8.141", "https://github.com/xemu-project/xemu/releases/download/v0.8.141/xemu-0.8.141-windows-x86_64.zip",
            "xemu-0.8.141-windows-x86_64.zip", "41e17e305b5b3e80d3a6d4336000077b362a2e38689684fd682a87090682a1c5", "xemu.exe", "", ["xemu.toml"]),
        // Numbered builds only: the "continuous" download is replaced on every Vita3K commit, so a
        // pinned hash stops matching and nobody can install it.
        Spec("vita3k", "Vita3K", "0.2.1-4661", "https://github.com/Vita3K/Vita3K-builds/releases/download/4661/vita3k-4661-1cc3d4b1a-windows-x86_64.7z",
            "vita3k-4661-1cc3d4b1a-windows-x86_64.7z", "b65fa98d6aff905e17bdd649a29c6b1167f537a70e1bcf15fd0c56dee55db22f", "Vita3K.exe", "--pref-path \"{DataRoot}\"", ["config.yml"])
    ];

    public static readonly IReadOnlyList<GrevStorePackageDefinition> Packages = Specs.Select(CreatePackage).ToArray();

    private static StandaloneEmulatorPackageSpec Spec(string id, string name, string version, string uri,
        string file, string sha, string executable, string arguments, IReadOnlyList<string> mutable) =>
        new(id, name, version, new Uri(uri), file, sha, executable, arguments, mutable,
            (binaryRoot, dataRoot, gamesRoot, biosRoot) => Configure(id, binaryRoot, dataRoot, gamesRoot, biosRoot));

    private static GrevStorePackageDefinition CreatePackage(StandaloneEmulatorPackageSpec spec)
    {
        var requiresInteractiveSystemSetup = spec.AppId is "rpcs3" or "xemu" or "vita3k";
        var notice = spec.AppId switch
        {
            "rpcs3" => "RPCS3 needs Sony's PlayStation 3 system software (PS3UPDAT.PUP, free from playstation.com). Put it in the BIOS folder, Downloads or a USB stick and Grevstation installs it for you.",
            "xemu" => "xemu needs your own MCPX boot ROM, flash BIOS and hard-disk image. Put them in the BIOS folder, Downloads or a USB stick and Grevstation sets them up for you.",
            "vita3k" => "Vita3K needs Sony's PlayStation Vita system software (PSVUPDAT.PUP, free from playstation.com). Put it in the BIOS folder, Downloads or a USB stick and Grevstation installs it for you.",
            "cemu" => "Cemu is preconfigured for the shared Games folder. Encrypted Wii U dumps need your keys.txt; put it in the BIOS folder and Grevstation copies it in.",
            "azahar" => "Azahar is preconfigured for Grevstation's game location. Encrypted 3DS content needs your aes_keys.txt; put it in the BIOS folder and Grevstation copies it in.",
            _ => $"{spec.DisplayName} is silently installed and connected to Grevstation's shared Games and BIOS locations. Open it only for optional custom configuration."
        };

        return new GrevStorePackageDefinition(
            PackageId: spec.AppId,
            InstallerId: "standalone-" + spec.AppId,
            Category: GrevStoreCategory.Emulator,
            App: new AppDefinition(spec.AppId, spec.DisplayName, AppKind.Emulator,
                InstallStrategy.GrevIdPortable, DataStrategy.GrevId,
                new AppLaunchDefinition(spec.ExecutableName, spec.BaseArguments, "{BinaryRoot}",
                    Path.GetFileNameWithoutExtension(spec.ExecutableName)), true,
                $"Profile-isolated {spec.DisplayName} emulator managed by Grevstation."),
            Presentation: new AppPresentationDefaults(
                spec.DisplayName,
                ColorFor(spec.AppId),
                PackageBrandingAssets.ForApp(spec.AppId)),
            Capabilities: AppPackageCapability.Install | AppPackageCapability.Update | AppPackageCapability.Repair |
                          AppPackageCapability.ProfileUninstall | AppPackageCapability.AppSettings |
                          AppPackageCapability.PresentationOverrides |
                          (requiresInteractiveSystemSetup
                              ? AppPackageCapability.ControllerProfile | AppPackageCapability.ControllerGuide
                              : AppPackageCapability.None),
            ControllerProfile: requiresInteractiveSystemSetup ? SetupControllerProfile() : AppControllerProfileDefaults.Empty,
            RuntimePolicy: new AppRuntimePolicy(AppWindowMode.Maximized, AppWindowReturnBehavior.KeepShellHidden),
            VersionPolicy: new AppVersionPolicy(spec.Version, false),
            Onboarding: requiresInteractiveSystemSetup ? SetupOnboarding(spec.DisplayName) : null,
            StoreDescription: $"Grevstation installs the official {spec.DisplayName} portable Windows build separately for each GrevID, preserving that profile's configuration and emulator data across trusted updates.",
            SetupNotice: notice,
            GrevstationIntegrations:
            [
                "Silent verified portable installation with no third-party setup wizard.",
                "Shared Grevstation Games and BIOS locations recorded during installation.",
                "Per-GrevID configuration and mutable emulator data are preserved across update and repair.",
                "Direct game launching through Grevstation with Return Home, Overlay and tracked playtime.",
                "Windows startup entries are removed by Grevstation's Store policy."
            ]);
    }

    private static void Configure(string appId, string binaryRoot, string dataRoot, string gamesRoot, string biosRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var appGamesRoot = Path.Combine(gamesRoot, appId switch
        {
            "dolphin" => "GameCube",
            "azahar" => "3DS",
            "rpcs3" => "PS3",
            "cemu" => "Wii U",
            "xenia" => "Xbox 360",
            "xemu" => "Xbox",
            "vita3k" => "PS Vita",
            _ => appId
        });
        Directory.CreateDirectory(appGamesRoot);
        File.WriteAllText(Path.Combine(dataRoot, "grevstation-paths.ini"),
            $"[Grevstation]{Environment.NewLine}Games={appGamesRoot}{Environment.NewLine}BIOS={biosRoot}{Environment.NewLine}",
            new UTF8Encoding(false));

        switch (appId)
        {
            case "dolphin":
                var dolphinConfig = Path.Combine(dataRoot, "Config");
                Directory.CreateDirectory(dolphinConfig);
                WriteIfMissing(Path.Combine(dolphinConfig, "Dolphin.ini"),
                    $"[General]{Environment.NewLine}ISOPaths = 2{Environment.NewLine}ISOPath0 = {appGamesRoot}{Environment.NewLine}ISOPath1 = {Path.Combine(gamesRoot, "Wii")}{Environment.NewLine}RecursiveISOPaths = True{Environment.NewLine}[Interface]{Environment.NewLine}ConfirmStop = False{Environment.NewLine}[Display]{Environment.NewLine}Fullscreen = True{Environment.NewLine}[AutoUpdate]{Environment.NewLine}UpdateTrack = {Environment.NewLine}");
                // Dolphin's usage-data question is a mouse-only box on first start. Answered "no"
                // unless the player has already been asked.
                var dolphinIni = Path.Combine(dolphinConfig, "Dolphin.ini");
                var dolphinLines = File.ReadAllLines(dolphinIni).ToList();
                if (!string.Equals(SystemFiles.IniFile.Get(dolphinLines, "Analytics", "PermissionAsked"), "True", StringComparison.OrdinalIgnoreCase))
                {
                    SystemFiles.IniFile.Set(dolphinLines, "Analytics", "Enabled", "False");
                    SystemFiles.IniFile.Set(dolphinLines, "Analytics", "PermissionAsked", "True");
                    File.WriteAllLines(dolphinIni, dolphinLines, new UTF8Encoding(false));
                }

                Directory.CreateDirectory(Path.Combine(gamesRoot, "Wii"));
                WriteIfMissing(Path.Combine(dolphinConfig, "GCPadNew.ini"),
                    "[GCPad1]" + Environment.NewLine +
                    "Device = XInput/0/Gamepad" + Environment.NewLine +
                    "Buttons/A = `Button A`" + Environment.NewLine +
                    "Buttons/B = `Button B`" + Environment.NewLine +
                    "Buttons/X = `Button X`" + Environment.NewLine +
                    "Buttons/Y = `Button Y`" + Environment.NewLine +
                    "Buttons/Z = `Shoulder R`" + Environment.NewLine +
                    "Buttons/Start = `Start`" + Environment.NewLine +
                    "Main Stick/Up = `Left Y+`" + Environment.NewLine +
                    "Main Stick/Down = `Left Y-`" + Environment.NewLine +
                    "Main Stick/Left = `Left X-`" + Environment.NewLine +
                    "Main Stick/Right = `Left X+`" + Environment.NewLine +
                    "C-Stick/Up = `Right Y+`" + Environment.NewLine +
                    "C-Stick/Down = `Right Y-`" + Environment.NewLine +
                    "C-Stick/Left = `Right X-`" + Environment.NewLine +
                    "C-Stick/Right = `Right X+`" + Environment.NewLine +
                    "Triggers/L = `Trigger L`" + Environment.NewLine +
                    "Triggers/R = `Trigger R`" + Environment.NewLine +
                    "D-Pad/Up = `Pad N`" + Environment.NewLine +
                    "D-Pad/Down = `Pad S`" + Environment.NewLine +
                    "D-Pad/Left = `Pad W`" + Environment.NewLine +
                    "D-Pad/Right = `Pad E`" + Environment.NewLine);
                break;
            case "azahar":
                var azaharConfig = Path.Combine(binaryRoot, "user", "config");
                Directory.CreateDirectory(azaharConfig);
                WriteIfMissing(Path.Combine(azaharConfig, "qt-config.ini"),
                    $"[UI]{Environment.NewLine}Paths\\gamedirs\\size=1{Environment.NewLine}Paths\\gamedirs\\1\\path={appGamesRoot.Replace("\\", "/")}{Environment.NewLine}Paths\\gamedirs\\1\\deep_scan=true{Environment.NewLine}fullscreen=true{Environment.NewLine}");
                // Closing from Grevstation must not stop at "close?". Azahar stores each setting
                // with a "\default" twin and ignores the value while that twin is true, which is
                // what it writes on its first exit, so both are set. Done once per install: a
                // player who turns the question back on keeps it.
                var azaharMarker = Path.Combine(azaharConfig, "grevstation-confirm-close.applied");
                var azaharIni = Path.Combine(azaharConfig, "qt-config.ini");
                var azaharLines = File.ReadAllLines(azaharIni).ToList();
                if (!File.Exists(azaharMarker))
                {
                    SystemFiles.IniFile.Set(azaharLines, "UI", "confirmClose\\default", "false");
                    SystemFiles.IniFile.Set(azaharLines, "UI", "confirmClose", "false");
                    File.WriteAllLines(azaharIni, azaharLines, new UTF8Encoding(false));
                    File.WriteAllText(azaharMarker, "Azahar close confirmation switched off by Grevstation.");
                }
                break;
            case "cemu":
                WriteIfMissing(Path.Combine(binaryRoot, "settings.xml"),
                    $"<?xml version=\"1.0\" encoding=\"utf-8\"?>{Environment.NewLine}<content><fullscreen>true</fullscreen><check_update>false</check_update><GamePaths><Entry>{System.Security.SecurityElement.Escape(appGamesRoot)}</Entry></GamePaths></content>{Environment.NewLine}");
                Directory.CreateDirectory(Path.Combine(binaryRoot, "mlc01"));
                break;
            case "rpcs3":
                // No welcome box or update prompt: game launches use --no-gui and must not stop
                // behind a mouse-only dialog. Grev Store owns RPCS3 updates.
                var rpcs3Gui = Path.Combine(binaryRoot, "GuiConfigs", "CurrentSettings.ini");
                WriteIfMissing(rpcs3Gui,
                    $"[main_window]{Environment.NewLine}infoBoxEnabledWelcome=false{Environment.NewLine}confirmationBoxExitGame=false{Environment.NewLine}[Meta]{Environment.NewLine}checkUpdateStart=false{Environment.NewLine}");
                // Closing a game from Grevstation must not stop at an "exit game?" box. Older
                // installs gain the key once; a value the player set is kept.
                var guiLines = File.ReadAllLines(rpcs3Gui).ToList();
                if (SystemFiles.IniFile.Get(guiLines, "main_window", "confirmationBoxExitGame") is null)
                {
                    SystemFiles.IniFile.Set(guiLines, "main_window", "confirmationBoxExitGame", "false");
                    File.WriteAllLines(rpcs3Gui, guiLines, new UTF8Encoding(false));
                }
                break;
            case "vita3k":
                // Without this, Vita3K's first start is a mouse-driven setup wizard. Firmware is
                // installed by SystemFilesService; the data folder comes from --pref-path.
                WriteIfMissing(Path.Combine(binaryRoot, "config.yml"),
                    "initial-setup: true" + Environment.NewLine +
                    "show-welcome: false" + Environment.NewLine +
                    "check-for-updates: false" + Environment.NewLine +
                    "boot-apps-full-screen: true" + Environment.NewLine);
                break;
            case "xenia":
                WriteIfMissing(Path.Combine(binaryRoot, "portable.txt"), string.Empty);
                // Xenia writes its full config around this on first start and keeps the value.
                WriteIfMissing(Path.Combine(binaryRoot, "xenia-canary.config.toml"),
                    $"[Display]{Environment.NewLine}fullscreen = true{Environment.NewLine}");
                break;
            case "xemu":
                // xemu treats an xemu.toml beside the executable as portable mode and keeps its
                // EEPROM plus user-selected MCPX/flash/HDD paths with this GrevID-owned package.
                // Fullscreen like every other Grevstation game. System file paths ([sys.files])
                // are filled in by SystemFilesService from the BIOS folder.
                WriteIfMissing(Path.Combine(binaryRoot, "xemu.toml"),
                    $"[display.window]{Environment.NewLine}fullscreen_on_startup = true{Environment.NewLine}");
                // No welcome window or update check: Grev Store owns xemu updates.
                var xemuConfig = Path.Combine(binaryRoot, "xemu.toml");
                var xemuLines = File.ReadAllLines(xemuConfig).ToList();
                var xemuChanged = false;
                foreach (var (table, key) in new[] { ("general", "show_welcome"), ("general.updates", "check") })
                {
                    if (SystemFiles.TomlFile.Get(xemuLines, table, key) is not null) continue;
                    SystemFiles.TomlFile.SetRaw(xemuLines, table, key, "false");
                    xemuChanged = true;
                }

                if (xemuChanged) File.WriteAllLines(xemuConfig, xemuLines, new UTF8Encoding(false));
                break;
        }

        EmulatorControllerDefaults.Apply(appId, binaryRoot, dataRoot);
    }

    private static void WriteIfMissing(string path, string content)
    {
        if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static AppControllerProfileDefaults SetupControllerProfile() => new(true,
    [
        new(AppControllerControl.DPadUp, new(AppControllerOutputKind.KeyboardShortcut, "UP")),
        new(AppControllerControl.DPadDown, new(AppControllerOutputKind.KeyboardShortcut, "DOWN")),
        new(AppControllerControl.DPadLeft, new(AppControllerOutputKind.KeyboardShortcut, "LEFT")),
        new(AppControllerControl.DPadRight, new(AppControllerOutputKind.KeyboardShortcut, "RIGHT")),
        new(AppControllerControl.A, new(AppControllerOutputKind.KeyboardShortcut, "ENTER")),
        new(AppControllerControl.B, new(AppControllerOutputKind.KeyboardShortcut, "ESCAPE")),
        new(AppControllerControl.X, new(AppControllerOutputKind.GrevKeyboard)),
        new(AppControllerControl.LeftTrigger, new(AppControllerOutputKind.MouseRightClick)),
        new(AppControllerControl.RightTrigger, new(AppControllerOutputKind.MouseLeftClick)),
        new(AppControllerControl.LeftStick, new(AppControllerOutputKind.MouseScroll)),
        new(AppControllerControl.RightStick, new(AppControllerOutputKind.MouseCursor))
    ]);

    private static AppOnboardingDefinition SetupOnboarding(string displayName) => new(
        $"{displayName} System Setup Controls",
        $"Grevstation's temporary keyboard and mouse controller layer is enabled so {displayName}'s user-owned system-file setup can be completed without a physical keyboard or mouse. Disable it below when setup is complete so the emulator receives normal native controller input.",
        [AppControllerControl.RightStick, AppControllerControl.RightTrigger, AppControllerControl.LeftTrigger,
            AppControllerControl.LeftStick, AppControllerControl.DPadUp, AppControllerControl.DPadDown,
            AppControllerControl.DPadLeft, AppControllerControl.DPadRight, AppControllerControl.A,
            AppControllerControl.B, AppControllerControl.X],
        ControllerProfileDisplayName: "Temporary Setup Controls",
        QuickDisableControllerProfileLabel: "Finish Setup and Use Native Controller",
        QuickDisableControllerProfileDescription: "Disables only Grevstation's temporary mouse and keyboard translation for this GrevID. The emulator's native controller input remains enabled and the setup controls can be restored from App Settings.");

    private static string ColorFor(string id) => id switch
    {
        "dolphin" => "#4C8BC9", "azahar" => "#5C4BB6", "rpcs3" => "#111827",
        "cemu" => "#2B579A", "xenia" => "#202020", "xemu" => "#107C10", "vita3k" => "#1428A0",
        _ => "#151923"
    };
}

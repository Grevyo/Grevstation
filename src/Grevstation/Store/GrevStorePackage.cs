using Grevstation.Apps;
using Grevstation.Input;
using Grevstation.Presentation;
using Grevstation.Store.Installers;

namespace Grevstation.Store;

public enum GrevStoreCategory
{
    Gaming,
    Emulator,
    Application,
    Media,
    Utility
}

public sealed record AppPresentationDefaults(
    string DisplayName,
    string TileColor = "#151923",
    string? IconAsset = null,
    string? TileMediaAsset = null,
    string? HeroMediaAsset = null);

public sealed record GrevStorePackageDefinition(
    string PackageId,
    string InstallerId,
    GrevStoreCategory Category,
    AppDefinition App,
    AppPresentationDefaults Presentation,
    AppPackageCapability Capabilities,
    AppControllerProfileDefaults? ControllerProfile = null,
    AppRuntimePolicy? RuntimePolicy = null,
    AppVersionPolicy? VersionPolicy = null,
    AppOnboardingDefinition? Onboarding = null,
    bool Featured = false,
    string? StoreDescription = null,
    string? SetupNotice = null,
    IReadOnlyList<string>? GrevstationIntegrations = null)
{
    public bool IsProfileInstall => App.InstallStrategy == InstallStrategy.GrevIdPortable;
    public AppRuntimePolicy EffectiveRuntimePolicy => RuntimePolicy ?? new AppRuntimePolicy();
}

public sealed class GrevStoreCatalogService
{
    private static readonly IReadOnlyList<GrevStorePackageDefinition> Packages =
    new GrevStorePackageDefinition[]
    {
        new GrevStorePackageDefinition(
            PackageId: "retroarch",
            InstallerId: RetroArchInstallerService.InstallerId,
            Category: GrevStoreCategory.Emulator,
            App: new AppDefinition(
                AppId: "retroarch",
                Name: "RetroArch",
                Kind: AppKind.Emulator,
                InstallStrategy: InstallStrategy.GrevIdPortable,
                DataStrategy: DataStrategy.GrevId,
                Launch: new AppLaunchDefinition(
                    Executable: "retroarch.exe",
                    Arguments: "-c \"{DataRoot}\\retroarch.cfg\"",
                    WorkingDirectory: "{BinaryRoot}",
                    ProcessName: "retroarch"),
                SupportsController: true,
                Description: "Profile-isolated multi-system emulator frontend with independent configuration, saves and RetroAchievements identity per GrevID."),
            Presentation: new AppPresentationDefaults(
                DisplayName: "RetroArch",
                TileColor: "#000000",
                IconAsset: PackageBrandingAssets.RetroArch),
            Capabilities:
                AppPackageCapability.Install |
                AppPackageCapability.Update |
                AppPackageCapability.Repair |
                AppPackageCapability.ProfileUninstall |
                AppPackageCapability.ControllerProfile |
                AppPackageCapability.AppSettings |
                AppPackageCapability.PresentationOverrides,
            ControllerProfile: AppControllerProfileDefaults.Empty,
            RuntimePolicy: new AppRuntimePolicy(
                AppWindowMode.Normal,
                // RetroArch may temporarily hide its main window while its own file browser,
                // core options or setup surfaces are active. The managed process lifetime—not
                // temporary HWND visibility—owns automatic return to Grevstation.
                AppWindowReturnBehavior.KeepShellHidden),
            VersionPolicy: new AppVersionPolicy(
                CurrentVersion: RetroArchInstallerService.SupportedVersion,
                NativeAutoUpdate: false),
            Featured: true,
            StoreDescription: "RetroArch is a multi-system emulation frontend that can run games from many classic consoles through individual emulator cores. Grevstation installs RetroArch as a Profile App so every GrevID can keep its own emulator environment, RetroAchievements identity, settings, saves and states without conflicting with another user on the same machine.",
            SetupNotice: "Core setup may be required: Grevstation configures RetroArch's shared Games and BIOS folders, profile data and fullscreen startup automatically. RetroArch may still need to be opened to download or configure the emulator cores required by your games. Grevstation never supplies copyrighted games or proprietary BIOS files.",
            GrevstationIntegrations:
            [
                "Profile-isolated install, configuration, saves and save states for the current GrevID.",
                "Trusted update and repair can replace only this GrevID's RetroArch binaries while preserving profile data.",
                "Launch through the Grevstation runtime for Return Home, Overlay, Running Apps, restart/recovery and tracked playtime.",
                "Grevstation sessions and playtime can feed the owning profile's activity, level and stats.",
                "Controller-first discovery, launch and app management inside the permanent Grevstation shell."
            ]),

        new GrevStorePackageDefinition(
            PackageId: "pcsx2",
            InstallerId: PCSX2InstallerService.InstallerId,
            Category: GrevStoreCategory.Emulator,
            App: new AppDefinition(
                AppId: "pcsx2",
                Name: "PCSX2",
                Kind: AppKind.Emulator,
                InstallStrategy: InstallStrategy.GrevIdPortable,
                DataStrategy: DataStrategy.GrevId,
                Launch: new AppLaunchDefinition(
                    Executable: "pcsx2-qt.exe",
                    Arguments: "",
                    WorkingDirectory: "{BinaryRoot}",
                    ProcessName: "pcsx2-qt"),
                SupportsController: true,
                Description: "Profile-isolated PlayStation 2 emulator with independent configuration, BIOS selection and application data per GrevID."),
            Presentation: new AppPresentationDefaults(
                DisplayName: "PCSX2",
                TileColor: "#0F2F6E",
                IconAsset: PackageBrandingAssets.PCSX2),
            Capabilities:
                AppPackageCapability.Install |
                AppPackageCapability.Update |
                AppPackageCapability.Repair |
                AppPackageCapability.ProfileUninstall |
                AppPackageCapability.ControllerProfile |
                AppPackageCapability.ControllerGuide |
                AppPackageCapability.AppSettings |
                AppPackageCapability.PresentationOverrides,
            ControllerProfile: new AppControllerProfileDefaults(
                Enabled: true,
                Mappings: DesktopMouseMappings(
                    new(AppControllerControl.A, new(AppControllerOutputKind.KeyboardShortcut, "ENTER")),
                    new(AppControllerControl.LeftShoulder, new(AppControllerOutputKind.KeyboardShortcut, "SHIFT TAB")),
                    new(AppControllerControl.RightShoulder, new(AppControllerOutputKind.KeyboardShortcut, "TAB")))),
            RuntimePolicy: new AppRuntimePolicy(
                AppWindowMode.Maximized,
                // PCSX2 temporarily hides its main Qt window while Windows-owned setup surfaces,
                // including the BIOS file picker, are active. Keep the shell hidden for the full
                // managed process lifetime; RuntimeSessionManager.SessionEnded still restores Grev
                // Home as soon as the real PCSX2 process exits.
                AppWindowReturnBehavior.KeepShellHidden),
            VersionPolicy: new AppVersionPolicy(
                CurrentVersion: PCSX2InstallerService.SupportedVersion,
                NativeAutoUpdate: false),
            Onboarding: new AppOnboardingDefinition(
                Title: "PCSX2 Setup Controls",
                Summary: "Grevstation has already completed PCSX2's normal first-run configuration. Emulated keyboard and mouse controls remain available for selecting your own BIOS or making custom changes. Once that is done, disable this Grev control layer below so PCSX2 receives only its normal native controller input. You can turn it back on at any time from PCSX2 App Settings.",
                ControllerGuideControls:
                [
                    AppControllerControl.RightTrigger,
                    AppControllerControl.LeftTrigger,
                    AppControllerControl.RightStick,
                    AppControllerControl.LeftStick,
                    AppControllerControl.X,
                    AppControllerControl.A,
                    AppControllerControl.B,
                    AppControllerControl.DPadUp,
                    AppControllerControl.DPadDown,
                    AppControllerControl.DPadLeft,
                    AppControllerControl.DPadRight,
                    AppControllerControl.RightShoulder
                ],
                ControllerProfileDisplayName: "Emulated Keyboard & Mouse",
                QuickDisableControllerProfileLabel: "Disable Emulated Keyboard & Mouse",
                QuickDisableControllerProfileDescription: "Use this after PCSX2 is configured. It only disables Grevstation's temporary keyboard/mouse translation for this GrevID; it does not disable PCSX2's native controller support or delete any mappings. The same switch remains available in App Settings."),
            Featured: true,
            StoreDescription: "PCSX2 is a PlayStation 2 emulator. Grevstation installs the official Stable Windows x64 portable build as a Profile App and gives each GrevID a separate PCSX2 data path so configuration, BIOS selection, memory cards and other emulator data do not silently mix between profiles.",
            SetupNotice: "BIOS required: put a PlayStation 2 BIOS dumped from a console you own in {BiosLocation}, then select it once inside PCSX2. Grevstation has already completed the normal first-run configuration, added {GamesLocation}, and enabled PCSX2's fullscreen controller interface. After BIOS selection, PCSX2 itself should never need to be opened unless you want custom configuration; launch PS2 games directly from Grevstation.",
            GrevstationIntegrations:
            [
                "Official PCSX2 Stable Windows x64 Qt portable package, pinned and SHA-256 verified before extraction.",
                "Profile-owned binaries for the current GrevID; PCSX2 Stable portable.txt redirects its DataRoot into persistent GrevID AppData.",
                "The selected shared BIOS and Games folders are created and configured automatically; Grevstation never supplies proprietary PlayStation 2 BIOS files.",
                "Trusted update and repair replace only PCSX2 binaries while preserving GrevID data and the shared BIOS/Games locations.",
                "Temporary per-GrevID Grev Desktop controls remain available for BIOS selection or custom configuration, with a one-press disable helper afterward.",
                "PCSX2 native controller support remains intact while Grevstation provides Return Home, Overlay, Running Apps, App Killer and tracked playtime around the emulator."
            ]),

        new GrevStorePackageDefinition(
            PackageId: "steam",
            InstallerId: SteamInstallerService.InstallerId,
            Category: GrevStoreCategory.Gaming,
            App: new AppDefinition(
                AppId: "steam",
                Name: "Steam",
                Kind: AppKind.GameLauncher,
                InstallStrategy: InstallStrategy.SystemInstalled,
                DataStrategy: DataStrategy.NativeAccount,
                Launch: new AppLaunchDefinition(
                    Executable: "%ProgramFiles(x86)%\\Steam\\steam.exe",
                    Arguments: "-gamepadui",
                    WorkingDirectory: "%ProgramFiles(x86)%\\Steam",
                    ProcessName: "steam",
                    SingleInstance: true,
                    AdditionalProcessNames: ["steamwebhelper"],
                    TrackDescendantProcesses: false,
                    ForceKillEntireProcessTree: false,
                    ActivationUri: "steam://open/bigpicture",
                    TrackForegroundUsageOnly: true),
                SupportsController: true,
                Description: "Steam game launcher opened directly into its controller-focused Big Picture interface, with native Steam account and game-library data left under Steam's control."),
            Presentation: new AppPresentationDefaults(
                DisplayName: "Steam",
                TileColor: "#1B2838",
                IconAsset: PackageBrandingAssets.Steam),
            Capabilities:
                AppPackageCapability.Install |
                AppPackageCapability.Repair |
                AppPackageCapability.LibraryMembership |
                AppPackageCapability.ControllerProfile |
                AppPackageCapability.ControllerGuide |
                AppPackageCapability.AppSettings |
                AppPackageCapability.PresentationOverrides |
                AppPackageCapability.AdminManagement,
            ControllerProfile: new AppControllerProfileDefaults(
                Enabled: true,
                Mappings: DesktopMouseMappings(
                    new(AppControllerControl.A, new(AppControllerOutputKind.KeyboardShortcut, "ENTER")),
                    new(AppControllerControl.LeftShoulder, new(AppControllerOutputKind.KeyboardShortcut, "SHIFT TAB")),
                    new(AppControllerControl.RightShoulder, new(AppControllerOutputKind.KeyboardShortcut, "TAB")))),
            RuntimePolicy: new AppRuntimePolicy(
                AppWindowMode.Maximized,
                AppWindowReturnBehavior.ReturnHomeWhenMinimizedOrHidden),
            VersionPolicy: new AppVersionPolicy(
                CurrentVersion: null,
                NativeAutoUpdate: true),
            Onboarding: new AppOnboardingDefinition(
                Title: "Steam Setup Controls",
                Summary: "Emulated keyboard and mouse controls are temporarily enabled so Steam can be updated, signed in and configured without reaching for a physical keyboard or mouse. Grevstation never stores your Steam username, password or Steam Guard details. Once Steam Big Picture is working with the controller, disable this Grev control layer below so Steam receives its normal native controller input. You can turn it back on at any time from Steam App Settings.",
                ControllerGuideControls:
                [
                    AppControllerControl.RightTrigger,
                    AppControllerControl.LeftTrigger,
                    AppControllerControl.RightStick,
                    AppControllerControl.LeftStick,
                    AppControllerControl.X,
                    AppControllerControl.A,
                    AppControllerControl.B,
                    AppControllerControl.DPadUp,
                    AppControllerControl.DPadDown,
                    AppControllerControl.DPadLeft,
                    AppControllerControl.DPadRight,
                    AppControllerControl.RightShoulder
                ],
                ControllerProfileDisplayName: "Emulated Keyboard & Mouse",
                QuickDisableControllerProfileLabel: "Disable Emulated Keyboard & Mouse",
                QuickDisableControllerProfileDescription: "Use this after Steam is signed in and Big Picture works with the controller. It only disables Grevstation's temporary keyboard/mouse translation for this GrevID; Steam's own native controller and Steam Input support remain untouched. The same switch stays available in App Settings."),
            Featured: true,
            StoreDescription: "Install or adopt Steam as a Global App and launch it from Grevstation directly into Steam's controller-focused Big Picture interface. Steam keeps its own Windows installation, account state, game libraries and self-updater; each GrevID independently decides whether Steam appears in their Grevstation library.",
            SetupNotice: "First launch: Steam may update itself and ask you to sign in or complete Steam Guard. Grevstation's temporary Emulated Keyboard & Mouse controls are enabled for setup, but Grevstation never stores Steam credentials. Once Big Picture is configured, use the setup popup or Steam App Settings to disable the emulated desktop controls.",
            GrevstationIntegrations:
            [
                "Official Steam Windows bootstrap installer with existing-install detection and native Steam self-updating left intact.",
                "Global App library membership is per GrevID even though the Steam Windows installation and game libraries are shared.",
                "Every Grevstation Open requests Steam's Big Picture surface explicitly, including when the single-instance Steam client is already running in the tray; -gamepadui remains the cold-start preference.",
                "Steam launcher playtime counts only while a Steam or Steam Web Helper window is foreground; tray/background lifetime is excluded.",
                "A successful first install/adoption launches through the Grevstation runtime immediately, so the same Big Picture activation runs without requiring a second Open action.",
                "Closing or minimizing the Steam UI returns to Grevstation like Discord; when a Steam-launched child game owns foreground, launcher-aware monitoring keeps Grevstation hidden so it does not jump over the game.",
                "Temporary per-GrevID Emulated Keyboard & Mouse controls support first-run updates, login, Steam Guard and setup, with the same reversible switch in App Settings.",
                "Launcher-safe runtime tracking follows Steam and steamwebhelper without adopting arbitrary game descendants, so Grevstation Close/Force Kill does not recursively kill a launched game process tree."
            ]),

        new GrevStorePackageDefinition(
            PackageId: "discord",
            InstallerId: DiscordInstallerService.InstallerId,
            Category: GrevStoreCategory.Application,
            App: new AppDefinition(
                AppId: "discord",
                Name: "Discord",
                Kind: AppKind.Application,
                InstallStrategy: InstallStrategy.SystemInstalled,
                DataStrategy: DataStrategy.NativeAccount,
                Launch: new AppLaunchDefinition(
                    Executable: "%LOCALAPPDATA%\\Discord\\Update.exe",
                    Arguments: "--processStart Discord.exe",
                    WorkingDirectory: "%LOCALAPPDATA%\\Discord",
                    ProcessName: "Discord",
                    SingleInstance: true,
                    TrackForegroundUsageOnly: true),
                SupportsController: false,
                Description: "Discord desktop for text, voice and video. The Windows-user Discord account/data stays native while Grevstation adds controller-first launch, navigation and app management."),
            Presentation: new AppPresentationDefaults(
                DisplayName: "Discord",
                TileColor: "#5865F2",
                IconAsset: PackageBrandingAssets.Discord),
            Capabilities:
                AppPackageCapability.Install |
                AppPackageCapability.Repair |
                AppPackageCapability.MachineUninstall |
                AppPackageCapability.LibraryMembership |
                AppPackageCapability.ControllerProfile |
                AppPackageCapability.ControllerGuide |
                AppPackageCapability.AppSettings |
                AppPackageCapability.PresentationOverrides |
                AppPackageCapability.AdminManagement,
            ControllerProfile: new AppControllerProfileDefaults(
                Enabled: true,
                Mappings: DesktopMouseMappings(
                    new(AppControllerControl.Y, new(AppControllerOutputKind.KeyboardShortcut, "CTRL K")),
                    new(AppControllerControl.LeftShoulder, new(AppControllerOutputKind.KeyboardShortcut, "SHIFT F6")),
                    new(AppControllerControl.RightShoulder, new(AppControllerOutputKind.KeyboardShortcut, "F6")),
                    new(AppControllerControl.Menu, new(AppControllerOutputKind.KeyboardShortcut, "CTRL SHIFT M")),
                    new(AppControllerControl.View, new(AppControllerOutputKind.KeyboardShortcut, "CTRL SHIFT D")),
                    new(AppControllerControl.LeftThumb, new(AppControllerOutputKind.KeyboardShortcut, "TAB")))),
            RuntimePolicy: new AppRuntimePolicy(
                AppWindowMode.Maximized,
                AppWindowReturnBehavior.ReturnHomeWhenMinimizedOrHidden),
            VersionPolicy: new AppVersionPolicy(
                CurrentVersion: null,
                NativeAutoUpdate: true),
            Onboarding: new AppOnboardingDefinition(
                Title: "Discord Controls",
                Summary: "Grevstation is translating your controller for Discord. These cards reflect the current resolved controller profile for this GrevID.",
                ControllerGuideControls:
                [
                    AppControllerControl.RightTrigger,
                    AppControllerControl.LeftTrigger,
                    AppControllerControl.RightStick,
                    AppControllerControl.LeftStick,
                    AppControllerControl.X,
                    AppControllerControl.B,
                    AppControllerControl.Y,
                    AppControllerControl.LeftShoulder,
                    AppControllerControl.RightShoulder,
                    AppControllerControl.Menu,
                    AppControllerControl.View,
                    AppControllerControl.LeftThumb
                ]),
            Featured: true,
            StoreDescription: "Install Discord Stable for the current Windows account and launch it through Grevstation. Discord keeps its normal account, updater and AppData; Grevstation layers a per-GrevID editable controller profile over the desktop app using a Steam-inspired desktop mouse layout plus Discord's keyboard-navigation shortcuts.",
            GrevstationIntegrations:
            [
                "Official Discord Stable Windows-user installation with native Discord self-updating left intact.",
                "Global App library membership is per GrevID even though the Windows installation is shared.",
                "Per-GrevID editable controller profile and reusable first-launch controller guide.",
                "Grev Desktop controls: right stick moves the pointer, RT left-clicks, LT right-clicks, left stick scrolls, X opens the keyboard and B sends Escape.",
                "Launch maximized through the Grevstation runtime for Return Home, Overlay, Running Apps and App Killer; playtime counts only while Discord is the foreground app, not while it sits in the tray."
            ])
    }.Concat(GrevReaderCatalog.Packages)
        .Concat(StandaloneEmulatorCatalog.Packages)
        .Concat(MediaCenterCatalog.Packages)
        .ToArray();

    public IReadOnlyList<GrevStorePackageDefinition> GetAll() => Packages;

    public GrevStorePackageDefinition? Find(string packageId) =>
        Packages.FirstOrDefault(package =>
            string.Equals(package.PackageId, packageId, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<AppControllerMapping> DesktopMouseMappings(
        params AppControllerMapping[] appSpecificMappings)
    {
        var mappings = new Dictionary<AppControllerControl, AppControllerOutput>
        {
            [AppControllerControl.DPadUp] = new(AppControllerOutputKind.KeyboardShortcut, "UP"),
            [AppControllerControl.DPadDown] = new(AppControllerOutputKind.KeyboardShortcut, "DOWN"),
            [AppControllerControl.DPadLeft] = new(AppControllerOutputKind.KeyboardShortcut, "LEFT"),
            [AppControllerControl.DPadRight] = new(AppControllerOutputKind.KeyboardShortcut, "RIGHT"),
            [AppControllerControl.B] = new(AppControllerOutputKind.KeyboardShortcut, "ESCAPE"),
            [AppControllerControl.X] = new(AppControllerOutputKind.GrevKeyboard),
            [AppControllerControl.LeftTrigger] = new(AppControllerOutputKind.MouseRightClick),
            [AppControllerControl.RightTrigger] = new(AppControllerOutputKind.MouseLeftClick),
            [AppControllerControl.LeftStick] = new(AppControllerOutputKind.MouseScroll),
            [AppControllerControl.RightStick] = new(AppControllerOutputKind.MouseCursor)
        };

        foreach (var mapping in appSpecificMappings)
        {
            mappings[mapping.Control] = mapping.Output;
        }

        return mappings
            .Select(pair => new AppControllerMapping(pair.Key, pair.Value))
            .ToArray();
    }
}

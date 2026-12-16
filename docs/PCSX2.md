# PCSX2 Profile-App Contract — Milestone 0.13

PCSX2 is Grevstation's second emulator integration and the first new Profile App built entirely on the Milestone 0.12 App Platform Backbone.

## App identity

- AppId: `pcsx2`
- PackageId: `pcsx2`
- InstallerId: `pcsx2`
- Kind: `Emulator`
- InstallStrategy: `GrevIdPortable`
- DataStrategy: `GrevId`
- supported Grevstation package version: `2.6.3`

Each persistent GrevID owns an independent PCSX2 installation and PCSX2 data root. Installing PCSX2 for one GrevID must not make it installed for another.

## Official package

Grevstation installs the official PCSX2 Stable Windows x64 Qt portable archive for v2.6.3:

```text
pcsx2-v2.6.3-windows-x64-Qt.7z
```

The package is pinned to the SHA-256 published on the official PCSX2 GitHub release:

```text
963AE6C82BC858A09115C2455247FEB76B453862C04F60D41EF80739D802AE60
```

The trusted installer downloads the archive directly from the official `PCSX2/pcsx2` release, verifies the SHA-256 before extraction, validates archive paths, and extracts without opening an installer wizard.

Grevstation does not execute package-supplied scripts.

## Profile layout

For a profile `<GrevID>`:

```text
C:\GrevCo\Grevstation\Profiles\<GrevID>\
├── Apps\
│   └── pcsx2\
│       ├── pcsx2-qt.exe
│       ├── portable.txt
│       └── PCSX2 package/runtime files
└── AppData\
    └── pcsx2\
        ├── PCSX2.ini with Grevstation's controller-first defaults
        ├── memory cards created/configured by PCSX2
        ├── game settings
        ├── covers/cache/resources
        └── other PCSX2 application data
```

The binary root is replaceable package content. The AppData root is persistent GrevID-owned application data.

## PCSX2 Stable portable data integration

PCSX2 Stable 2.6.3 does **not** support the later `-datapath` command-line option. Grevstation must not pass that argument to Stable 2.6.3.

Instead, PCSX2 2.6.3's own portable-mode implementation reads `portable.txt` from the application root. If the file contains a relative path, PCSX2 combines that path with its application root and uses the resulting folder as DataRoot.

Grevstation therefore writes a per-install `portable.txt` whose contents resolve from:

```text
Profiles\<GrevID>\Apps\pcsx2
```

to:

```text
Profiles\<GrevID>\AppData\pcsx2
```

The exact relative path is generated with `Path.GetRelativePath`; it is not hard-coded to one Grevstation root or Windows account.

After PCSX2 generates a version-correct configuration, Grevstation points its BIOS search path at the machine BIOS folder selected during Grevstation setup and adds the selected Games folder as a recursive game-list path. Fresh installs are marked setup-complete and configured to start in PCSX2's fullscreen Big Picture interface. Update and repair preserve an existing PCSX2 configuration instead of replacing user choices.

## BIOS boundary

PCSX2 requires a PlayStation 2 BIOS to run games. The BIOS is proprietary and Grevstation must never download, bundle, mirror, scrape or otherwise provide BIOS files.

What Grevstation does instead is every step after the player has their own dump (see
`docs/SYSTEM_FILES.md`): it finds a PS2 BIOS in the BIOS folder, Downloads, Desktop, Documents,
old PCSX2 folders or a USB stick (recognised by its ROM directory, not its name), copies it into
the BIOS folder, and selects it in `PCSX2.ini` (`[Folders] Bios` and `[Filenames] BIOS`). This
runs on install, on repair and before every PS2 game launch, so nobody opens PCSX2 to pick a BIOS.

With several BIOS images and none chosen yet, a USA one is preferred, then Europe, then Japan;
PCSX2 runs games of any region on any region's BIOS. A BIOS the player chose in PCSX2 is never
replaced.

If no BIOS is found, the Store notice and the launch message say exactly that: put a BIOS dumped
from a PlayStation 2 you own in the BIOS folder, Downloads or a USB stick, and Grevstation sets it
up by itself. The folder path shown resolves from Grevstation's machine defaults.

## Windows prerequisite

PCSX2's supported Windows build requires the Microsoft Visual C++ x64 runtime. Grevstation checks this prerequisite before accepting PCSX2 as healthy. If it is missing, Install/Repair may download Microsoft's official x64 v14 redistributable and install it silently (`/install /quiet /norestart`) through the [Install Helper](INSTALL_HELPER.md), with no UAC prompt.

## Install workflow

Fresh install:

1. require a persistent Primary GrevID;
2. ensure the supported Windows runtime prerequisite is available;
3. refuse to overwrite a non-empty unverified `Apps\pcsx2` target;
4. download the pinned official PCSX2 archive;
5. verify the published SHA-256;
6. validate archive entries before extraction;
7. extract to temporary staging with no visible PCSX2 setup wizard;
8. verify `pcsx2-qt.exe` exists in a recognised package layout;
9. move verified binaries into `Profiles\<GrevID>\Apps\pcsx2`;
10. create the persistent GrevID PCSX2 data structure and the selected machine BIOS/Games folders;
11. write `Apps\pcsx2\portable.txt` so PCSX2 Stable resolves DataRoot to the GrevID AppData folder;
12. start PCSX2 with its supported `-testconfig` option and require a successful exit;
13. apply the verified PCSX2 settings contract: selected BIOS folder, recursive Games folder, completed setup wizard and fullscreen Big Picture startup;
14. register the installed manifest only after the executable has passed that startup/configuration self-test.

A failed fresh install removes only the newly created PCSX2 binary root. Persistent GrevID AppData is not treated as disposable installer staging.

## Health

The PCSX2 package health check validates:

- profile-owned binary root exists;
- `pcsx2-qt.exe` exists;
- required Microsoft Visual C++ x64 runtime is present;
- profile-owned PCSX2 data root exists;
- selected machine BIOS folder exists;
- `portable.txt` exists and resolves exactly to the current GrevID's PCSX2 AppData root.

A missing BIOS file does **not** make the package itself damaged. Grevstation reports the installation as healthy while clearly reminding the user that their own dumped BIOS still needs to be put in the BIOS folder, Downloads or a USB stick; selecting it is automatic (see "BIOS boundary").

## Update and repair

PCSX2 uses the common 0.12 trusted lifecycle while retaining package-specific implementation.

Update/Repair:

- ensure the Windows runtime prerequisite is available;
- download and verify the pinned supported PCSX2 package;
- never replace the GrevID AppData root;
- stage new binaries separately;
- move the old binary root to a temporary backup;
- commit the verified new binary root;
- regenerate the GrevID `portable.txt` redirect;
- run PCSX2's `-testconfig` startup/configuration self-test;
- restore the previous binary root if replacement or validation fails;
- re-register the supported version only after the new package passes validation.

This allows future Grevstation PCSX2 version bumps without deleting BIOS configuration or other PCSX2 profile data.

## Uninstall

Normal Profile App uninstall removes only:

```text
Profiles\<GrevID>\Apps\pcsx2
```

It intentionally preserves:

```text
Profiles\<GrevID>\AppData\pcsx2
```

including the user's own BIOS files, PCSX2 configuration, memory cards and other application data. Removing that persistent data, if ever offered, must be a separate explicitly destructive action.

Uninstall must never affect another GrevID.

## Controller/runtime behavior

PCSX2 declares native controller support, and Grevstation now skips the desktop setup wizard in favour of PCSX2's fullscreen Big Picture interface. Unusual controller hardware may still require setup interaction (BIOS selection is automatic), so Grevstation retains an **enabled temporary per-GrevID controller profile** named `Emulated Keyboard & Mouse` as a fallback.

Default temporary setup mappings:

- D-pad -> keyboard arrow navigation;
- A -> Enter;
- B -> Escape;
- X -> Grev on-screen keyboard;
- LT -> right mouse click;
- RT -> left mouse click;
- Left Stick -> mouse scroll;
- Right Stick -> mouse cursor;
- LB -> Shift+Tab;
- RB -> Tab.

These mappings augment PCSX2 only while the Grev controller profile is enabled. They do not disable, replace or rewrite PCSX2's own native controller configuration.

On the first eligible PCSX2 app activation, Grevstation opens the reusable controller guide. It explains why the emulated keyboard/mouse layer is enabled, displays the resolved setup controls and exposes a `Disable Emulated Keyboard & Mouse` helper. The helper:

- applies only to the current persistent GrevID;
- saves the same controller profile with `Enabled = false`;
- preserves all mappings so the layer can be re-enabled later;
- does not alter PCSX2 native controller support;
- does not change BIOS, emulator or gamepad configuration;
- dismisses the guide after the request;
- is mirrored by the normal App Settings controller-profile toggle.

The guide keeps `Close` as its initially focused action so an accidental first A press cannot disable the setup controls. If the temporary controller profile is disabled, future launch guides are naturally suppressed because the resolved Grev controller profile is no longer active. Re-enabling `Emulated Keyboard & Mouse` from App Settings restores the saved/default mappings without rebuilding them.

Grevstation still owns the surrounding console-shell behavior:

- controller-first Store/install flow;
- Return Home system shortcut;
- Grev Overlay system shortcut;
- Running Apps;
- App Killer;
- tracked session/playtime;
- Switch/restart/close lifecycle;
- maximized application activation;
- return to Grevstation if the PCSX2 window is minimized/hidden.

System Grevstation shortcuts retain higher priority than app/native controller input.

## Presentation

PCSX2 initially uses the standard neutral Grevstation package artwork placeholder until an approved PCSX2 default artwork asset is added. This does not block installation or runtime work.

Per-GrevID presentation overrides use the same 0.12 presentation contract as RetroArch and Discord.

## Milestone acceptance

Milestone 0.13 is not physically accepted until the target Grevstation Windows machine confirms:

1. PCSX2 appears in Grev Store as a Profile App.
2. The BIOS notice shows the selected machine-wide BIOS and Games paths.
3. Download completes using the official verified portable package.
4. `pcsx2-qt.exe` is installed under the current GrevID's `Apps\pcsx2` root.
5. The selected machine-wide BIOS and Games folders are created and written into `PCSX2.ini`.
6. `Apps\pcsx2\portable.txt` resolves PCSX2 Stable DataRoot into the current GrevID's AppData folder.
7. PCSX2 passes its `-testconfig` startup validation before install/repair is accepted.
8. Open launches PCSX2 without unsupported command-line options.
9. First launch skips the desktop setup wizard and opens PCSX2's fullscreen Big Picture interface.
10. With a PS2 BIOS in the BIOS folder, Downloads or a USB stick, it is copied in and selected in `PCSX2.ini` without opening PCSX2; the setup guide stays controller-accessible for the temporary desktop-control fallback.
11. `Disable Emulated Keyboard & Mouse` disables only the Grev layer for the current GrevID and PCSX2 native controller input remains functional.
12. App Settings can re-enable/disable the same `Emulated Keyboard & Mouse` profile.
13. Return Home/Overlay continue to work.
14. Another GrevID does not automatically inherit this PCSX2 install or controller-profile override.
15. Repair preserves the AppData/BIOS folder.
16. Profile uninstall removes binaries but preserves AppData/BIOS.

Do not mark physical acceptance from CI alone.

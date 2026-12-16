# Emulator update checklist

Run this on the gaming PC, with only a controller, before merging new emulator versions.

## Set up

1. Copy the profile's saves somewhere safe first.
2. Install the test build: on the pull request, open Checks, then the build run, and
   download the `Grevstation-Installer` artifact.
3. In Grev Store, update each emulator below. Every update must finish without a mouse.

## Versions

| Emulator | From | To |
| --- | --- | --- |
| PCSX2 | 2.6.3 | 2.8.2 |
| Dolphin | 2606a | 2609b |
| RPCS3 | 0.0.42-20021 | 0.0.44-20772 |
| Azahar | 2126.1.1 | 2127.1.1 |
| Xenia Canary | aee0871 | ff7fc3b |
| xemu | 0.8.136 | 0.8.141 |
| Vita3K | rolling build of 2026-09-17 | 0.2.1-4661 |

Cemu 2.6 and RetroArch 1.22.2 are already the latest stable versions.

## For every emulator

- [ ] The game starts fullscreen with no question, welcome or update window.
- [ ] The controller works in the game.
- [ ] A save made before the update still loads.
- [ ] Closing the game from Grevstation returns home with no "are you sure?".

## Extra checks

- [ ] PCSX2: the BIOS is still selected after the update.
- [ ] RPCS3: firmware is still installed; on a fresh profile, PS3UPDAT.PUP installs by itself.
- [ ] Vita3K: a fresh install works, then PSVUPDAT.PUP installs by itself.
- [ ] Dolphin: try one GameCube game and one Wii game.

## If one fails

Put that emulator's previous version, link and hash back in `StandaloneEmulatorCatalog.cs`
(or `PCSX2InstallerService.cs`) and merge the rest. Save states may not load in a different
emulator version; in-game saves should.

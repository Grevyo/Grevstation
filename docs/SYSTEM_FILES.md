# System files: BIOS, firmware and keys

Some emulators need files from the console itself. Grevstation **never downloads them**: PS2 BIOS
images, Xbox boot ROMs and flash images, and console keys are copyrighted and must come from
hardware the player owns. What Grevstation does is everything after that, so nobody has to pick a
file in an emulator menu.

## Where it looks

1. The shared BIOS folder (Settings → Storage).
2. When something an emulator needs is still missing: Downloads, Desktop, Documents,
   `Documents\PCSX2\bios`, `%AppData%\PCSX2\bios`, RetroArch `system` folders, xemu's folder and
   every removable drive (USB stick, SD card), three folders deep.

Recognised files are copied into the BIOS folder (never moved). A file is recognised by content,
not just its name:

| File | How it is recognised |
|---|---|
| PS2 BIOS | 2–8 MB `.bin/.rom/.rom0/.ps2` whose ROM directory has `RESET` and `ROMVER` |
| `PS3UPDAT.PUP`, `PSVUPDAT.PUP`, `PSP2UPDAT.PUP` | Sony `SCEUF` header |
| Xbox MCPX boot ROM | 512 bytes, name contains `mcpx` |
| Xbox flash | 256 KB or 1 MB `.bin` with a known BIOS name |
| Xbox hard disk | `.qcow2` |
| Wii U `keys.txt` | lines of 32 hex characters |
| 3DS `aes_keys.txt` | file name |
| RetroArch BIOS (`scph5501.bin`, `sega_101.bin`, `bios_CD_U.bin`, `dc_boot.bin`, `syscard3.pce`, `gba_bios.bin`, …) | exact name the core looks for plus its real size; Dreamcast files go in `dc\` |

## What happens with them

Runs after an emulator installs or is repaired, and again right before every game launch:

- **PCSX2**: sets `[Folders] Bios` and `[Filenames] BIOS` (a USA, then Europe, BIOS is
  preferred; a BIOS the player chose is never replaced).
- **RPCS3**: runs `rpcs3.exe --installfw PS3UPDAT.PUP` once, then closes RPCS3. Games start
  with `--no-gui --fullscreen`.
- **Vita3K**: runs `Vita3K.exe --firmware` for the firmware and font packages.
- **xemu**: fills `[sys.files] bootrom_path`, `flashrom_path` and `hdd_path`; starts fullscreen.
- **Cemu / Azahar**: copies `keys.txt` / `aes_keys.txt` in (only encrypted dumps need them).
- **RetroArch**: the core a game needs is downloaded from libretro's buildbot the first time
  that system is played (no Core Downloader trip). PS1 and Saturn cores that refuse to boot
  without a BIOS are skipped when there is none: PCSX ReARMed and Yabause (built-in BIOS) go
  first instead, so the game still starts.

PS3 and Vita system software is free from playstation.com; the player puts the `.PUP` in Downloads
or on a USB stick and Grevstation installs it. If something is still missing, the launch message
names exactly which file and where to put it.

## Without asking

- **A little after start** Grevstation runs one deep scan in the background.
- **When a USB stick or SD card is plugged in** it scans that drive a few seconds later.

Either way, files are only copied into the BIOS folder and a notification lists them; each
emulator applies them at its next launch, so a firmware install never starts during a game.

## Settings → BIOS & Firmware

Lists each system with a tick when its file is in the BIOS folder (keys are marked optional),
and has a **Scan this PC and USB drives** button for the pad.

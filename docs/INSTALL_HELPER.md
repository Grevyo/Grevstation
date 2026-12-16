# Grevstation Install Helper

Some Grev Store packages can only be installed with administrator rights: Steam, the Microsoft
Visual C++ runtime that PCSX2 needs, GrevReader, and (when their installers ask for it) Plex HTPC
and Jellyfin Media Player. Windows shows those as a UAC prompt on the secure desktop, which a
controller cannot answer. The Install Helper removes that prompt.

## How it works

- `GrevstationInstallHelper.exe` is a small Windows service (`GrevstationInstallHelper`, runs as
  LocalSystem, demand start). It stops itself after three idle minutes.
- It is **approved once**: the controller setup app asks for it right after a fresh install. If
  that was declined, or Grevstation was installed before the helper existed, the Grev Store asks
  once the first time a package needs it. After that, Store installs never prompt again.
- Grevstation downloads an installer as it always has, then asks the helper over the named pipe
  `Grevstation.InstallHelper.v1` to run it, giving only a **package id** and the **file path**.
- The helper:
  1. looks the id up in its built-in catalog (`src/Shared/InstallHelperContract.cs`); anything else is refused;
  2. opens the file **as the calling user** (impersonation), so it can't be used to read files that user can't;
  3. copies it into `C:\Program Files\Grevstation Install Helper\Staging\` (administrator-only), so it can't be swapped after checking;
  4. checks **that copy**: Valve's or Microsoft's Authenticode signature, a pinned SHA-256, or, for GrevReader, the SHA-256 in GrevReader's own release manifest, which the helper downloads itself;
  5. runs it with the catalog's fixed silent arguments, never with arguments from the request.
- Elevated installers are never given a destination folder. That is why Kodi, which installs
  into a per-GrevID folder, is never run elevated, and neither is Discord (a per-user install).

## Updates and removal

- A registered helper updates itself from the latest Grevstation GitHub release
  (`GrevstationInstallHelper.exe` plus its `.sha256.txt`) when Grevstation needs a newer one, so
  changing the catalog doesn't need another approval. Releases publish both assets automatically.
- Bump `InstallHelperContract.Version` and the helper's csproj `<Version>` together whenever the
  catalog or protocol changes.
- Uninstalling Grevstation asks the helper to remove itself (`--remove-request`). Its files are
  deleted at the next restart. An administrator can also run
  `GrevstationInstallHelper.exe --unregister`.

## Uninstalling GrevReader

GrevReader's own uninstaller sits in a folder any program can write to, so running it as
LocalSystem would be unsafe. Grevstation deletes the program folder itself, with the player's own
rights, and asks the helper only to remove GrevReader's fixed "Installed apps" entry and shortcuts
(`forget-grevreader`). The helper runs nothing and takes no path. Voices and game profiles stay.

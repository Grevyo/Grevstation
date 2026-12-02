# Renaming Grev Home to Grevstation

Grevstation is the same product that shipped as Grev Home (0.18.0 and earlier). 0.19.0 is the
bridge release: it carries every existing install across without losing data, sign-ins or settings.

## What moves over automatically

| Old (Grev Home) | New (Grevstation) | How |
|---|---|---|
| `C:\GrevCo\GrevHome` (app, profiles, games, BIOS, saves) | `C:\GrevCo\Grevstation` | Setup renames the folder (instant, same drive) and leaves a junction at the old path, so absolute paths saved in profiles, emulator configs and the game library still resolve. If the folder is locked, setup installs into the old folder and the app keeps using it. |
| Installer AppId `{EA4D6CAE-…}` | unchanged | Grevstation installs as an upgrade, not a second app. |
| `GrevHome.exe`, "Grev Home" shortcuts and Start menu folder | removed | `[InstallDelete]` in `Grevstation.iss`. |
| Grev.dad device credential `GrevHome/grev.dad/…` | `Grevstation/grev.dad/…` | Moved on first read by `WindowsCredentialSecretStore`. |
| Run entry `GrevHome` (start with Windows) | `Grevstation` | `WindowsStartupService.MigrateLegacyEntry` at startup keeps the on/off choice. |
| Data marker product `GrevHome` | `Grevstation` | Adopted by `LocalDataSchemaService`. |
| `GREV_HOME_ROOT` | `GREVSTATION_ROOT` | Old name still honoured. |
| `GREV_HOME_*` variables for launched apps | `GREVSTATION_*` | Both are set. |
| `GREVHOME_SIGNING_*` secrets | `GREVSTATION_SIGNING_*` | Old names used as a fallback. |

Deliberately unchanged, because they are shared with grev.dad or stored in synced data:
the `api/grev-home/...` endpoints, the `grev-home` stats source id, `grevhome:` favourite keys,
the built-in guest username and the `grevHome` field in the sync response.

## Rollout order (this matters)

Installed copies of Grev Home check `Grevyo/Grev-Home` for updates and only accept downloads
from `github.com/Grevyo/Grev-Home/releases/download/` named `GrevHomeSetup.exe`.

1. **Merge this branch while the repo is still called Grev-Home.** CI publishes v0.19.0 with both
   `GrevstationSetup.exe` and a `GrevHomeSetup.exe` copy, under Grev-Home URLs, so existing installs
   update to Grevstation by themselves.
2. Wait until the machines you care about have updated (open Grev Home on each, or install
   0.19.0 by hand).
3. Delete or rename the placeholder `Grevyo/Grevstation` repo, then rename `Grevyo/Grev-Home` to
   `Grevyo/Grevstation` in GitHub settings. History, releases, issues and secrets come with it.
4. Update grev.dad (the `grev-dad-site` repo): its download button points at
   `Grevyo/Grev-Home/releases/latest/download/GrevHomeSetup.exe` (`src/site-worker.ts`), and its
   "Grev Home" pages, widget and `grev-home-logo.png` describe this app. Point the download at
   `Grevyo/Grevstation/releases/latest/download/GrevstationSetup.exe` and rebrand those spots to
   Grevstation. grev.dad's own logos are not affected.
5. Only after that, create the new `Grev-Home` repo. Doing so removes GitHub's redirect from the
   old name, so any install still on 0.18 or earlier will need 0.19.0 installed by hand.
6. Update your local clone: `git remote set-url origin https://github.com/Grevyo/Grevstation.git`.

If a new Grev Home project ever runs on the same PC as Grevstation, give it its own data folder:
`C:\GrevCo\GrevHome` stays as a junction into Grevstation's data.

# Grevstation updates

Grevstation keeps itself up to date the same way Grev Home does. You never need to go back to the
desktop or download a new installer.

## How a release reaches a PC

1. **Publish:** merge a version bump (`<Version>` in `src/Grevstation/Grevstation.csproj` and
   `MyAppVersion` in `installer/Grevstation.iss`) to `main`. CI builds, signs (when the signing
   secrets are set) and publishes the GitHub release with `GrevstationSetup.exe` and its
   `.sha256.txt`.
2. **Check:** Grevstation asks GitHub for the latest release about 20 seconds after it starts, and
   every 6 hours after that. It only accepts assets from
   `https://github.com/Grevyo/Grevstation/releases/download/…`.
3. **Prepare:** the installer is downloaded **in the background** to `C:\GrevCo\Grevstation\Updates\<version>\`
   and checked against the release's SHA-256. Only the newest prepared installer is kept.
4. **Install:** the verified installer runs in update mode (`--update`). It waits for Grevstation
   to close, installs silently, keeps all profiles, games, saves and settings, and starts
   Grevstation again.

## When it installs

- **When you choose Update now:** in the "update ready" prompt, or in Settings → Updates.
- **At night**, unless **Install updates at night** is switched off. This happens between about
  3 and 5 am, plus up to an hour of delay that is fixed per PC, so PCs don't all update at once.
  It needs nothing running and no input for 15 minutes.
- **At the next start, if the PC was off overnight.** If an update has been ready for 20 hours,
  the login screen shows a 15-second countdown. Press **Not now** (B) to put it off for a few hours.

If an install fails, the same version isn't tried again for 6 hours, so a broken installer can't
loop.

## What you see

- An **"update ready" prompt** on Home, at most once a day, with the release notes. It offers
  Update now, Later, and the night-install switch. All of it works with a controller; B means Later.
- **Settings → Updates** shows the current version, the status, when it last checked, the release
  notes, Update now, Check for updates and the night-install switch.
- After an update, a notification says which version was installed, with its notes.

State is kept in `Data\update-preferences.json`. The schedule rules are in `UpdatePolicy`
(`src/Grevstation/Updates/UpdatePreferences.cs`) and are tested by `tests/Updates`.

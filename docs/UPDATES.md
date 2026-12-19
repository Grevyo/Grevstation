# Grevstation updates

Grevstation keeps itself up to date the same way Grev Home does. You never need to go back to the
desktop or download a new installer.

## How a release reaches a PC

1. **Publish:** merge a version bump (`<Version>` in `src/Grevstation/Grevstation.csproj` and
   `MyAppVersion` in `installer/Grevstation.iss`) to `main`. CI builds, signs (when the signing
   secrets are set) and publishes the GitHub release with `GrevstationSetup.exe` and its
   `.sha256.txt`.
2. **Announce:** `https://grev.dad/api/grevstation/latest` reads the newest release and returns its
   version, notes, installer address and SHA-256, cached for a few minutes.
3. **Check:** Grevstation asks grev.dad about 20 seconds after it starts, and every 6 hours after
   that. If grev.dad is down, takes over 10 seconds or gives an answer that can't be used, it asks
   GitHub instead. Either way it only accepts files from
   `https://github.com/Grevyo/Grevstation/releases/download/…`, and grev.dad's answer must point at
   the installer of the exact version it announces.
4. **Prepare:** the installer is downloaded **in the background** to `C:\GrevCo\Grevstation\Updates\<version>\`
   and checked against the release's SHA-256. Only the newest prepared installer is kept.
5. **Install:** the verified installer runs in update mode (`--update`). It waits for Grevstation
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
- **Settings → Updates** shows the current version, the status (including whether grev.dad or
  GitHub answered), when it last checked, the release
  notes, Update now, Check for updates and the night-install switch.
- **Check for updates** (Settings or Activity Center) never downloads on its own: when it finds a
  new version it asks "Download and update" or "Not now". If that version is already downloaded
  and checked, it shows the ready prompt instead. Background checks still download quietly so the
  night install can happen.
- After an update, a notification says which version was installed, with its notes.

State is kept in `Data\update-preferences.json`. The schedule rules are in `UpdatePolicy`
(`src/Grevstation/Updates/UpdatePreferences.cs`) and are tested by `tests/Updates`.

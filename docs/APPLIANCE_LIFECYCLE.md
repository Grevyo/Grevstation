# Grevstation appliance lifecycle

This document covers Grevstation's runtime/appliance behaviour during active feature development.

## Release boundary

Release tooling is in place:

- **Installer:** the controller-first installer (`docs/CUSTOM_INSTALLER.md`) wraps an embedded Inno Setup engine.
- **Updates:** the in-app updater (`Updates/GrevstationUpdateService.cs`).
- **Versioning:** a release is published when the three-part version in `Grevstation.csproj` and `installer/Grevstation.iss` rises on main.
- **Start with Windows:** per-user, see `docs/MACHINE_SETTINGS.md`.
- **Code signing:** CI signs `Grevstation.exe`, the installer engine and `GrevstationSetup.exe` when the signing certificate secrets are set. See "Code signing" in `docs/INSTALLER.md`.

The project remains a normal WPF application for development and testing. This document is about runtime ownership and recovery, not release packaging.

## Single shell owner

Only one Grevstation process may own the shell/runtime state in a Windows session.

If a second development instance is launched while Grevstation is already running, it signals the existing instance to surface itself and then exits. This prevents duplicate runtime/session ownership.

## Running in the background

Power menu -> **Run in Background** hides the shell and puts a Grevstation icon in the Windows
notification area. The process, and everything online, keeps running:

- presence heartbeats continue, so friends still see the player online (privacy settings apply);
- linked-account upkeep and Grev.dad sync carry on;
- play invites are still checked every 15 seconds. A new one shows a Windows notification, and the
  usual Accept/Decline prompt appears as soon as the shell is back;
- playtime keeps counting for anything Grevstation already launched.

While in the background, controller navigation is ignored so presses go to whatever is on screen.
Any of these brings the shell back where it was left: clicking the tray icon or a notification,
the tray menu's **Open Grevstation**, the Return Home shortcut (LB + RB + View by default), or
starting Grevstation again. The tray menu also has **Close Grevstation**. Code:
`MainWindow.BackgroundMode.cs`.

## Startup ordering

Controller polling starts only after MainWindow has explicitly initialized its integration graph and established the initial route.

Feature initializers must not secretly initialize sibling systems. Shared runtime foundations are initialized by the shell bootstrap before feature surfaces depend on them.

## Crash evidence

Grevstation writes fatal exception details to:

`C:\GrevCo\Grevstation\Logs\grevstation-crash.log`

or the equivalent `Logs` directory under `GREVSTATION_ROOT`.

A shell-session marker is also written under `Data\Runtime`. A normal Grevstation exit removes the marker. If the next launch finds an existing marker, the previous shell did not record a clean exit and the lifecycle log records that fact.

Release builds restart themselves after a fatal crash, so a controller-only player is never left
on the Windows desktop: the dying process starts `Grevstation.exe --after-crash`, which waits up to
20 seconds for the single-instance lock instead of quitting. Crash times are kept in
`Data\Runtime\crash-restarts.txt`; after 3 crashes within 10 minutes it stops restarting and
the lifecycle log says so (`CrashRestartPolicy`). Development (Debug) builds never restart.

## Runtime application recovery

Recovery of launched applications remains owned by `RuntimeSessionManager`.

On Grevstation startup it:

- loads persisted runtime session records
- revalidates process identities rather than trusting stale PIDs
- drops sessions whose processes are no longer alive
- can rediscover declared process groups for supported global apps
- deduplicates overlapping recovered sessions
- rewrites runtime state after cleanup
- does not invent playtime for an app that ended while Grevstation was not running

This recovery behaviour is part of the backbone and should be physically stress-tested before release work begins.

## Sleep and resume

The existing MainWindow remains the Grevstation shell across Windows sleep/resume.

On resume Grevstation refreshes controller configuration and runtime/session surfaces and reasserts borderless maximized presentation when MainWindow is the active console surface.

If a tracked external app currently owns the console surface and MainWindow is deliberately hidden, resume must not force Grevstation over that app.

## Deferred until feature readiness

The following are intentionally parked:

- final executable packaging/distribution
- self-contained publish profiles
- application installer/upgrader
- application uninstaller
- Windows startup registration
- release versioning
- rollback installer slots
- release CI/payload validation
- code signing
- graphical installer/updater
- Explorer shell replacement

When Grevstation reaches backbone + feature readiness, these will be designed against the final application/data contracts rather than constraining development prematurely.

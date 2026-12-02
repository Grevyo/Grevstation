# Cloud saves

An optional bridge from a local GrevID's per-app save data (`Profiles/<GrevID>/Saves/<AppId>`) to
Grev.dad, so a save can be restored on another Grevstation machine - the same non-negotiable
local-first rule as every other Grev.dad feature in `docs/GREV_DAD.md`: the local save folder
stays authoritative, cloud saves are opt-in per app, and Grev.dad being unreachable never blocks
or interrupts launching or playing that app.

## Scope

Cloud saves use a canonical GrevID-owned save folder for transport. RetroArch writes there directly.
`EmulatorCloudSaveAdapter` transactionally captures the real profile-owned save locations used by
PCSX2, Dolphin, Azahar, RPCS3, Cemu, Xenia, xemu and Vita3K before hashing/upload, and applies a
downloaded copy back only while the emulator is closed. A locked or unreadable file fails the whole
operation; Grevstation never calls a partial capture successful.

xemu is the deliberate partial-coverage case: saves stored inside its full virtual hard-disk image
cannot be separated safely without uploading that entire disk. Grevstation syncs its EEPROM and
separate memory-unit data and permanently shows this limitation in App Settings. Xenia's combined
content folder is covered, but installed content can exceed the 300 MB limit; that is also explicit.

## `GrevDadSaveSyncService`

Follows the same contract `GrevDadProfileSyncService` already establishes for progression:
`GrevDadAccountService` remains authoritative for link validity, and this service only transports
local data after that authority confirms the device link.

- `IsEnabledAsync` / `SetEnabledAsync` - per-app, per-GrevID opt-in, off by default. Enabling cloud
  saves for one app never enables it for another.
- `GetStatusAsync` - never makes a network call. Computed from local state (the enabled flag, a
  local manifest, and a content hash of the save folder) plus the account service's already-cached
  link snapshot, so checking status never slows down or blocks opening Settings.
- `UploadAsync` / `DownloadAsync` - the only calls that touch the network. Both return a fully
  formed `CloudSaveState` rather than throwing for expected outcomes (disabled, not linked,
  offline, nothing to sync yet); only a genuinely unexpected failure surfaces as
  `CloudSaveStatus.Error`.
- `CheckRemoteAsync` - a lightweight network call (`HEAD`, no archive download) that tells a real
  conflict apart from an ordinary one-sided change: it compares the local content hash against the
  hash as of the last upload/download, and the remote's `X-Grev-Updated-At` timestamp against the
  remote timestamp Grevstation last knew about, and reports `CloudSaveStatus.Conflict` only when
  *both* sides changed since that last sync. Only local changed keeps reporting
  `LocalChangesPending`; only remote changed reports `RemoteChangesAvailable`. Best-effort by
  design - every caller falls back to the network-free `GetStatusAsync` on failure rather than
  blocking on it.
- `ResolveConflictAsync(grevId, appId, keepLocal)` - the explicit choice a conflict needs: `true`
  pushes this device's save over the remote one (an ordinary upload), `false` pulls the remote save
  down over this device's (an ordinary download, with the same non-destructive backup-before-replace
  safety). There is no merge - cloud saves are transport only and never inspect save content.
- `GetEnabledAppsAsync` - every app under a GrevID that currently has cloud saves turned on, read
  from the per-app manifest files since there is no separate index. Used by the sign-in sweep below.

### Safety

- **Downloads never overwrite in place.** The archive is fully extracted to a staging directory
  first; only once that succeeds is the existing local save folder moved aside to a timestamped
  `<AppId>.backup-<timestamp>` sibling and the staged save moved into its place. A truncated
  download or a failure partway through extraction can never leave a half-written save folder, and
  a bad restore can always be recovered from its backup.
- The staging directory is a sibling of the save folder itself (under the same `Saves` root), not
  the system temp directory - `Directory.Move` fails across drives on Windows, and Grevstation's root
  is not guaranteed to share a drive with `%TEMP%`.
- Archives over 300 MB are rejected before upload rather than silently accepted, as a guard against
  a save folder pointed at something that isn't really a save. Grev.dad advertises its own lower
  limit (`limits.cloudSaveMaxBytes`, 95 MB, because Cloudflare refuses larger request bodies) and
  Grevstation uses whichever is smaller.
- `capabilities.cloudSaves` says whether the server stores saves at all. When it is `false`, or a
  save call answers 503, Grevstation explains that cloud saves are not enabled on that server and
  leaves local saves untouched.
- Uploads advertise an archive SHA-256 in `X-Grev-Content-SHA256`; downloads verify that header when
  Grev.dad returns it. A mismatch aborts before extraction and leaves live saves alone.
- Emulator restore targets are independently staged and swapped with timestamped backups. Capture
  and restore refuse to run while the corresponding emulator process is open.
- The local content hash (`GrevDadSaveSyncService.ComputeLocalHash`, internal but exposed for
  testing) is order-independent over every file's relative path and bytes; it is used only to
  answer "has anything changed since the last sync" locally and is never itself sent anywhere.

## Steam-like launch/download and automatic upload

Before an enabled app or emulated game launches, Grevstation performs the lightweight remote check.
A one-sided newer cloud copy is downloaded and safely applied before starting. A genuine two-sided
conflict blocks launch and directs the player to Keep This Device / Use Cloud. Offline or unlinked
state never blocks local play.

`GrevDadCoordinator.QueueSaveSyncAfterLocalHistory` is subscribed to the same
`RuntimeSessionManager.SessionHistoryCommitted` event `QueueSyncAfterLocalHistory` already uses for
progression sync (`MainWindow.SessionHistory.cs`): after a completed session's local history
commits, if that app has cloud saves enabled for its primary participant, Grevstation first runs the
same lightweight `CheckRemoteAsync` conflict check Settings uses. If it comes back clean the current
save data uploads in the background, same as before; if it detects a genuine conflict (the save also
changed on another device since the last sync), the upload is skipped and a Warning notification is
published instead - a conflict is never silently resolved by whichever device happens to close the
app last. A failed upload remains locally detectable as pending, produces an Activity Center
warning, and is retried after the next completed session or at the next sign-in. Manual Sync Now
remains available.

Manual Restore from Cloud remains available in Settings. Automatic pre-launch download only occurs
for an unambiguous one-sided remote update; conflicts always require the player's choice.

## Sign-in sweep

`GrevDadCoordinator` also runs a one-time check the first time each GrevID appears in
`SessionContext.SignedInUsers` during a Grevstation run (mirroring the sign-in edge
`GrevDadProfileSyncService` already reacts to via `_session.Changed`): for every app
`GetEnabledAppsAsync` reports as opted in, it calls `CheckRemoteAsync` and publishes one summary
notification through the existing Activity Center `NotificationService` - a Warning if any app has a
genuine conflict, otherwise an Info if any app has a newer cloud save waiting. Nothing downloads or
uploads automatically from this sweep; it only surfaces what needs the player's attention in
Settings. Like every other Grev.dad call, a failure or timeout here is swallowed rather than
delaying or blocking sign-in.

## Conflict resolution

A conflict only exists when *both* sides changed since Grevstation's last known-common state for that
app - an ordinary one-sided change (only local, or only remote) is not a conflict and is handled by
the existing Sync Now / Restore from Cloud actions. When App Settings > Cloud Saves shows a conflict,
it presents two explicit choices instead of a status line: **Keep This Device's Save** (upload,
overwriting the remote copy) or **Use Cloud Save** (download, overwriting the local copy with the
same backup-before-replace safety every restore already has). Neither Grevstation nor Grev.dad ever
merges the two - cloud saves are transport only and have no save-format awareness to merge with.

## Settings surface

App Settings > Cloud Saves (`AppSettingsView`, mirroring the page's existing General/Presentation/
Controller Profile sections): a toggle, a status line built from `CloudSaveState`, and Sync Now /
Restore from Cloud buttons. The view only displays whatever state it is given and raises intent
events; `MainWindow.AppSettings.cs` owns every actual `GrevDadSaveSyncService` call, the same
separation the page's other sections already keep.

## Storage

- Local manifest (enabled flag, last-uploaded content hash, last upload/download timestamps): one
  JSON file per app under `Profiles/<GrevID>/Connections/GrevDad/cloud-saves/<AppId>.json`,
  matching where `GrevDadProfileSyncService` already keeps its own sync cursor
  (`Connections/GrevDad/sync.json`).
- Remote: `HEAD`/`GET`/`PUT api/grev-home/saves/{appId}`, bearer-authenticated with the same per-GrevID
  device credential every other Grev.dad call uses. Saves belong to the Grev.dad account, so every
  GrevID linked to that account (another PC, a reinstall) sees the same save. The server side is
  documented in the grev-dad-site repo at `docs/grev-home-cloud-saves.md`.

## Library games

A game launched from the library runs under its own GameId, but writes its saves through its
emulator. `GameLaunchResolver.GetHostAppId(platform)` is the single platform → emulator map used
both to launch the game and to pick its cloud-save setting, so the pre-launch download and the
post-session upload use the emulator's setting (for example, every PS2 game uses PCSX2's).
Turning cloud saves on for an emulator therefore covers every game played through it.

| Emulator | Synced | Not synced |
| --- | --- | --- |
| RetroArch (all cores) | SaveRAM and save states | – |
| PCSX2 | Memory cards and save states | – |
| Dolphin | GameCube cards, Wii NAND saves, save states | – |
| Azahar | NAND, SD data and save states | Large installed titles can exceed the size limit |
| RPCS3 | `dev_hdd0/home` (saves, trophies, user data) | Installed games in `dev_hdd0/game` |
| Cemu | `mlc01/usr/save` | – |
| Xenia Canary | `content` folder | Large installed updates/DLC can exceed the size limit |
| Vita3K | `ux0/user` | – |
| xemu | EEPROM and memory units | **Game saves** (inside the virtual hard disk) |

## Restoring on a new PC

When a profile is linked (during account creation or later from Edit Profile), Grevstation syncs,
downloads `account-data`, and turns cloud saves on for every app listed in its `cloudSaves` where
this profile has no local save data yet. The normal pre-launch check then sees a one-sided newer
cloud copy and applies it before the app starts. Apps that already have local saves are left
alone, so linking never creates a conflict by itself.

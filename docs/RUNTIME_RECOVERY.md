# Milestone 0.9 — Runtime Recovery & Overlay Hardening

Milestone 0.9 makes Grevstation's managed external-app runtime survive Grevstation itself being closed or restarted while an app remains open.

## Runtime state location

Grevstation persists active managed sessions to:

```text
C:\GrevCo\Grevstation\Data\Runtime\sessions.json
```

The file is written atomically through `sessions.json.tmp` and replaced only after serialization completes.

Runtime persistence is recovery metadata, not an app catalogue and not a source of truth for installed applications.

## Persisted session identity

Each active session records:

- LaunchSessionId
- AppID and app display name
- Primary GrevID captured at launch
- launch participants captured at launch
- launch time
- last time Grevstation observed an exact tracked process alive
- runtime state
- original root PID
- every tracked process as **PID + Windows process start time**

PID alone is never sufficient for recovery.

Windows can reuse a PID after a process exits. A recovered process must match both the persisted PID and its persisted process start time before Grevstation treats it as the same process.

The same exact-identity validation is used before Switch, graceful Close and Force Close.

## Recovery behaviour

When Grevstation starts, RuntimeSessionManager reads the persisted state before the normal shell finishes loading.

For each persisted session:

1. validate the recovery record;
2. validate each saved process identity against Windows;
3. recover the session only if at least one exact process is still alive;
4. restore the original AppID, Primary GrevID, participants, launch time and tracked process identities;
5. restart the normal process-tree monitor;
6. expose that session through the existing Running Apps and Grev Overlay runtime surfaces.

A recovered session therefore remains the same LaunchSessionId rather than becoming a fake new launch.

## Stale sessions and playtime safety

If no exact saved process is alive when Grevstation returns, the recovery record is discarded.

Grevstation deliberately does **not** guess when that app ended and does not add uncertain playtime from a stale recovery record. This avoids duplicate or fictional playtime if Grevstation previously crashed during finalization.

If the app is still alive when Grevstation returns, monitoring resumes and the normal eventual app exit records the full session duration from the original launch time.

## Heartbeat

While a managed app remains alive, Grevstation updates the persisted runtime state periodically and whenever important state changes, including:

- a new child process is discovered;
- the app enters Closing state;
- a session starts;
- a session ends;
- Grevstation itself is closing.

A runtime-state write failure never intentionally terminates the managed app or shell. Runtime continues in memory.

## Restart App

Restart App is available from Running Apps and from the Grev Overlay for the current managed app.

Restart is a managed runtime operation:

1. snapshot the original session's AppID, Primary GrevID and launch participants;
2. verify the same AppID is still registered for the original launch profile;
3. request a normal graceful close;
4. wait for the exact tracked processes to exit;
5. if necessary, escalate to the existing managed force-close path;
6. refuse to launch a duplicate if the old exact process remains alive;
7. relaunch the registered AppID using the original Primary GrevID and participants;
8. create a new LaunchSessionId for the replacement process tree.

Restart never trusts a persisted executable command or arbitrary path from the recovery JSON. The AppID must still resolve through Grevstation's installed-app model.

## Development runtime test app

0.9 includes a development-only runtime test registration so the recovery stack can be physically tested before the package installers exist.

It is enabled only when the Grevstation process starts with:

```text
GREVSTATION_RUNTIME_TEST=1
```

While enabled, Grevstation registers **Grev Runtime Test** as a Windows-installed utility. It resolves to Windows Character Map when available, with Notepad as a fallback. The app uses the normal Installed Apps -> RuntimeSessionManager path; there is no special launch bypass.

When Grevstation later starts without the flag, the test manifest is removed again. This prevents the development helper from becoming a permanent fake Installed App.

## Boundaries

0.9 does not yet persist the Grevstation signed-in lobby itself. After Grevstation restarts, a still-running external app can be recovered independently of whether users have signed back into the shell.

0.9 also does not invent an end time for an app that both started and ended while Grevstation was absent.

These are deliberate safety boundaries rather than silent guesses.

## Physical acceptance test

Start the source build with the runtime-test flag enabled, then:

1. sign in and open Installed Apps;
2. verify **Grev Runtime Test** is present and launch it;
3. verify Grevstation hides while the Windows test utility runs;
4. use Return Home and confirm the app remains listed in Running Apps;
5. switch back to the app;
6. open Grev Overlay and verify Resume, Switch App, Restart, Close, Running Apps, App Killer and Return Home are reachable by controller;
7. choose Restart and verify the old process closes before the replacement starts;
8. leave the test app running, close Grevstation itself, then start the same runtime-test source build again;
9. sign in and verify the existing external app is recovered as a Running App rather than duplicated;
10. verify Switch / Overlay actions still target that recovered process;
11. close the recovered app and verify the runtime session clears normally.

A PID shown in diagnostics may change after Restart. The recovered pre-restart session must never attach to an unrelated process that merely reused an old PID.

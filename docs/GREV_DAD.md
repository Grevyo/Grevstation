# Grev.dad account connection model

Grev.dad is **not a separate Grevstation login type** and is **not required for Grevstation to work**.

A persistent Grevstation user always starts as a local account with its own immutable GrevID and Username. That local account may later be linked to a Grev.dad account so selected profile/stat/community information can be published online.

The local Grevstation machine remains the source of truth.

## Core model

```text
Local Grevstation account
  GrevID
  Username
  DisplayName
  local playtime
  local achievements
  local profile data
        |
        +-- optional Grev.dad connection
                authentication token
                player/community identity
                upload/sync state
```

Grev.dad does not replace the local account. Linking it must not:

- create a second local profile;
- change the GrevID;
- change the immutable local Username automatically;
- rename or move the profile folder;
- make local sign-in depend on internet access;
- make launching apps depend on internet access;
- make playtime or achievements depend on internet access;
- destroy local data when the connection is removed or unavailable.

## Login behavior

The Grevstation `Who's playing?` screen presents:

- persistent local profiles;
- Guest.

It does not present Grev.dad as another account type.

A local profile that has been linked to Grev.dad may later show a connected badge/status on its existing profile card, but it remains the same local Grevstation account and signs in locally in exactly the same way.

## Grev.dad purpose

Grev.dad is an optional online/community publishing layer.

Examples of information Grevstation may publish for a linked account include:

- GrevID/player identity required to associate the online record;
- chosen public profile information;
- Display Name/profile presentation intended for the online player profile;
- total and per-app/game playtime;
- achievements and achievement progress;
- other locally recorded stats we explicitly choose to expose later.

That online information can then support future Grev.dad features such as:

- a signed-up player directory;
- player profiles;
- friends/following;
- comparing hours, games, stats or achievements;
- activity/community surfaces.

Grev.dad is **not** intended to be the authoritative storage location for the Grevstation profile, saves, settings or runtime state. Cloud saves (`docs/CLOUD_SAVES.md`) are the one save-related exception to "publish only," and even there Grev.dad is a transport target for a copy, never the authority: the local save folder stays authoritative, syncing is opt-in per app, and it is only ever offered after a completed local session rather than being the thing a save is read from at launch.

## Offline-first contract

Grevstation must behave normally with no internet connection at all.

If Grev.dad is offline, unreachable, slow, under maintenance, DNS fails, authentication expires or the user's connection disappears:

1. local sign-in continues normally;
2. local apps and Grevstation features continue normally;
3. playtime continues to be recorded locally;
4. achievements continue to be recorded locally;
5. profile/stat changes continue to be stored locally;
6. Grev.dad publishing is marked pending/failed without interrupting the user;
7. eligible pending updates can be retried later when connectivity returns.

No normal Grevstation screen should sit waiting for Grev.dad before it can continue.

Connection attempts and publishing should therefore be asynchronous/non-blocking from the user's point of view. Grevstation should use reasonable retry/backoff rather than repeatedly hammering an unavailable server.

## Data direction and conflict rule

For Grevstation-owned stats, the normal direction is:

```text
Local Grevstation state
        ↓
queued/pending online update
        ↓
Grev.dad community/profile copy
```

The Grev.dad copy must not overwrite newer local playtime, achievements or other locally authoritative state simply because the server has older data.

If we later add genuinely server-owned community data, such as a friend request, that data is separate from locally authoritative gameplay/profile state and should have its own explicit model.

## Multiple users

Each persistent local Grevstation account can independently link its own Grev.dad identity. One Grevstation machine may therefore have several GrevIDs, each with a different Grev.dad connection and upload state.

Guest is local/shared temporary usage and does not become a persistent Grev.dad-linked identity.

## Creating and linking accounts

Account creation offers two equal choices after the username and role:

- **Create offline account** – the account is created and, if it is the first account on the PC,
  signed straight in on the controller that pressed the button. Nothing touches the network.
- **Create + link Grev.dad** – the account is created locally first (so it always exists, whatever
  happens online), then an approval code is requested automatically. The person approves it either
  in the Grevstation browser (signing in to Grev.dad if asked) or at `grev.dad/link-grev-home` on a
  phone. Grevstation polls in the background, returns from the browser by itself once approved, and
  restores the account's level, achievements, statistics and cloud saves (see `CLOUD_SAVES.md`).
  Expired or denied codes offer a new code; an unreachable server offers *Try again* or *Continue
  offline*. Guest-role accounts only get the offline choice.

Right after first-run setup on a PC with no accounts, Grevstation goes straight to account creation
(Cancel still returns to Login). Later launches always start at Login.

Edit Profile uses the same link request and automatic approval check for accounts that were
created offline.

## Unlinking

Unlinking Grev.dad only removes/disables the online connection and its credentials.

It must not delete the local Grevstation account, GrevID, profile, playtime, achievements, saves, settings or other local data.

The exact API, authentication and queue implementation belongs to the later Account Connections milestone, but this offline-first boundary is non-negotiable.
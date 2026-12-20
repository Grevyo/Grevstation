# Grevstation Profiles & Roles

Milestone 0.10 turns local accounts into the reusable Grevstation profile foundation.

## Identity

Each persistent local profile has three identity layers:

- **GrevID** — permanent machine/profile-folder identity.
- **Username** — permanent local username.
- **Display Name** — editable presentation name.

Changing Display Name never renames Username, GrevID or the profile folder.

Profiles also have:

- an optional local **Status / Tagline** of up to 60 characters;
- an optional local **About** field of up to 160 characters.

Both are presentation data and are edited through the controller-first popup keyboard.

## Roles and permissions

Roles are persistent profile data. Authorization is centralized through `AccountAuthorizationService` rather than scattered role checks.

Initial roles:

- **Admin** — full current Grevstation administration.
- **Standard** — normal player/app/files/session/controller use without account or machine administration.
- **Guest** — restricted player use with app launch, own-profile editing and assigned-controller use.

The first profile is always Admin and Grevstation refuses to demote the final remaining Admin.

## Profile pictures

Profiles can use either a built-in avatar preset or a custom local photo.

Built-in avatar tiles are intentionally compact symbol-only choices. Their name is shown outside the tile so focus/highlight changes do not cause text overflow.

Custom photos are selected through Grevstation's own controller-first photo picker. Supported input formats are PNG, JPG, JPEG and BMP, up to 10 MB.

When a custom photo is saved, Grevstation copies the image into that GrevID's profile root and stores only the local avatar filename in `profile.json`. The original source image may then be moved or deleted without breaking the profile picture.

An Admin Primary User can open **Manage Profiles & Players** from Who's Playing. Local profiles which are not signed in may be deleted with a second-press confirmation. The built-in Guest and final Admin are protected. Deleted profile folders move to `Data\DeletedProfiles` so an accidental deletion remains recoverable.

**Start fresh from Who's Playing.** The login screen has a **Start Fresh** button whenever local accounts exist, so every account can be removed without choosing one first. If any Admin has a controller password, any one Admin's password is asked for (otherwise Start Fresh would be a way around everyone's passwords); if none has, selecting it twice within 10 seconds confirms. It does exactly what Remove All Accounts does, below.

**Start fresh.** Manage Profiles also has **Remove All Accounts** (Admin only, select it twice within 10 seconds). It works from the login screen too: choose **Manage Profiles**, and sign in as an Admin (with its password, if it has one); it opens straight to Manage Profiles without going to Home. It signs everyone out and moves every local account, including the signed-in Admin, the final Admin and any damaged profile folder, into one `Data\DeletedProfiles\<time>-all-accounts-...` folder, then returns to an empty login screen. The next account created becomes the Admin. The built-in Guest, `_GuestShared`, games on disk, installed apps and machine settings are untouched. It is refused while any app is running. Accounts linked to grev.dad stay on grev.dad; only this PC's copies move.

Custom photos are rendered on Login, Profile & Players, View Profile and Edit Profile.

## Text entry

Create Account and Edit Profile use the shared `ControllerQwertyKeyboard` overlay rather than permanent inline keyboards.

The keyboard is an internal Grevstation surface inside the existing `MainWindow` and contains:

- number row 1–0;
- QWERTY row;
- ASDF row;
- ZXCV row;
- Shift for upper/lower case;
- Space;
- Backspace;
- Clear;
- Done;
- Cancel.

Controller directional focus is kept inside the keyboard while it is open. B cancels the keyboard rather than leaving the underlying account/profile page.

## Grev Level and activity

View Profile includes a local progression/activity layer driven by real Grevstation runtime data rather than a manually editable level number.

The first profile stats source is **Grevstation**. It reads each GrevID's existing `Stats\playtime.json` and combines it with currently active managed runtime sessions for that GrevID.

The profile displays:

- Grev Level;
- XP progress toward the next level;
- total Grevstation tracked time;
- completed session count;
- unique managed apps played;
- currently running managed app count;
- last tracked activity;
- Connected Stats sources.

Recent activity, most-played apps and milestones are profile widgets (Edit Profile > Profile
Tiles), the same widgets grev.dad shows, rather than fixed panels.

### Initial XP contract

Grev XP is deterministic and reconstructable from Grevstation data:

- **1 XP per tracked minute**;
- **20 XP per completed managed-app session**;
- **100 XP per unique managed app played**.

The XP required to advance from the current level is:

```text
250 + ((current level - 1) × 150)
```

Level starts at 1. Progression is calculated from activity and is not stored as an authoritative editable number.

Live managed-app time can contribute to the displayed total/XP while an app is running. Session-completion XP is only added once the managed session has actually completed.

## Milestones

Milestones are calculated from the same authoritative Grevstation activity rather than stored as independent unlock flags. This means they can be rebuilt safely from profile stats.

The initial baseline includes milestones for:

- first completed managed-app session;
- 1, 10 and 100 Grevstation tracked hours;
- 5 and 20 unique managed apps;
- 50 completed sessions;
- reaching Grev Level 5 and Level 10.

Locked milestones show their current progress. Earned milestones remain earned because the underlying activity totals remain authoritative.

## Connected Stats provider model

Profile activity is provider-based through `IProfileStatsSource`.

`GrevstationProfileStatsSource` is the first real provider. Future providers can independently contribute profile-facing data without changing the permanent identity model. Intended examples include:

- Playnite library/playtime/history;
- emulator-specific playtime and game history;
- RetroAchievements achievements/progress;
- Steam/Xbox/other account data where a supported connection exists;
- game-specific statistics providers.

External/imported providers do **not** automatically increase Grev Level. This prevents the same hours from being double-counted when, for example, Grevstation and Playnite both know about the same gaming session. A future progression policy can explicitly decide which external achievements or events should contribute XP.

The Connected Stats area only shows providers that actually exist. Grevstation does not fabricate a Playnite or emulator connection before one has been built/configured.

## Signed-in players and controllers

A signed-in player and a controller assignment are separate session concepts.

A controller can be:

- assigned to a signed-in player;
- reassigned to another signed-in player;
- **unassigned without signing that player out**.

After unassignment the player remains in the current session with `No controller assigned` and can receive a controller again later.

Each signed-in player can also expose View, Edit, Sign Out and Make Primary actions where the current Primary User's role permits them.

## Custom photo picker

The profile photo picker stays inside Grevstation rather than opening a separate fullscreen WPF window. It can browse normal user locations and ready drives, shows folders plus supported image files, and returns the chosen image to the existing profile-edit draft.

Entering and leaving the photo picker preserves unsaved Display Name, Status / Tagline, About, role and avatar choices until Save Profile is selected.

## Boundaries before app work

Pinned/favourite games, favourite platform, game artwork showcases and similar app-backed profile content should be added once the Grevstation app library/installer supplies real selectable app identities. The profile should not store fake placeholder games just to make the page look fuller.

Profile content and progression are data. Themes are presentation. Future theme changes must not alter GrevID, profile metadata, progression, milestones, playtime or connected provider data.

## Still later

Permanent Username migration, profile export/import, profile retirement/deletion workflows, Grev.dad linking and richer online/community profile data remain separate future work.

The next stats-provider work can add a real Playnite adapter and/or emulator/RetroAchievements providers without redesigning View Profile.

## Profile tile

The **profile tile** (formerly the public card) is how a player appears in friends lists, on Home's friends row, on Who's Playing and at the top of their own profile. It is the same 285 × 145 shape as app and game tiles (`ProfileTileView`): the tile art, a presence dot (and ✓ VERIFIED), avatar, name, level/XP, play time and sessions, and what they are playing or their headline. Unread messages show as a badge.

- **Tile art**: a banner preset, or the player's own picture or **animated GIF** (Edit Profile → Banner & Tile Art). GIFs are decoded once into a capped set of frames (`GifAnimation`) and play locally; the copy shared through grev.dad is still a still image.
- **Animated scenes** (Edit Profile → Banner & Tile Art → Animated Scenes): Forest Run, Matchday, Skyline Flight, Night Sky, Beach, Grev Bounce (the logo bouncing like an old DVD player, changing colour at each wall), Neon Highway, Storm City, Warp Speed, Deep Blue and Full Throttle (`ProfileTileScenes`). Each is drawn from simple shapes in a 400 × 200 space and scaled to fill the tile; a scene replaces the banner or picture. The banner at the top of the profile is the tile's art enlarged, so the scene and animation play there too. Saved as `TileScene`, sent locally as the card's `scene`.
- **Profile backdrop** (Edit Profile → Banner & Tile Art → Profile Backdrop): what plays softly behind the whole profile page, chosen apart from the tile scene: the banner art, or any scene. Saved as `BackdropScene`.
- **Tile animation**: None, Shimmer, Pulse, Heartbeat, Aurora, Drift, Sparkle, and the bigger ones: Lightning, Glitch, Embers, Rainbow, God Rays, Blizzard, Code Rain, Neon Edge, Bass Drop and Confetti (Edit Profile → Tile Animation, with a live preview). Animations play on top of a scene too. Animations are brush/opacity layers at 30 fps that stop when the tile leaves the screen. The choice is saved in `presentation.json` (`TileAnimation`) and read from a friend's card as `animation` when grev.dad sends it; From 0.38 the animation, scene and backdrop travel with the public card (`animation`, `scene`, `backdropScene`), so friends' tiles, banners and backdrops match; a GIF banner up to 1.35 MB is shared as the GIF itself.
- **On the profile page** the player's own tile sits in the header, and its art (with the animation) spreads behind the top of the page and fades out, so the tile and the profile read as one piece.

The grid of widgets on the profile is the **Profile Board** (it used to be called Profile Tiles).


Tick boxes (visible details) are large themed toggles; A on a controller flips the focused one, like Space on a keyboard.

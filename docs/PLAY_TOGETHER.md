# Play together

Play a retro game online with a grev.dad friend. No mouse, no router settings and no RetroArch menus.

1. In **Installed apps & games**, open a game's menu, choose **App Settings**, then **Play together with a friend**.
2. Choose a friend. Grevstation gets the game ready and sends the invite.
3. The friend sees "Ann wants to play" and presses **Play now**.
4. Both consoles open RetroArch and connect.

## What it needs

- Both profiles linked to grev.dad, and friends with each other.
- Both players have **their own copy of the same version of the game** in their library. Grevstation never sends games.
- The same RetroArch version on both. Grevstation installs a fixed version, so being up to date is enough.

Supported: NES, SNES, Mega Drive, 32X, Master System, PC Engine, Atari 2600 and arcade (FBNeo). Other
systems are left out because RetroArch can't keep two consoles in step on them.

Arcade games that also need a parent or BIOS zip need the same copies of those on both PCs. Only the
game's own zip is compared.

## How it works

| Job | Who does it |
|---|---|
| Passing the invite and room code between two friends | grev.dad (`/api/grev-home/play/invites`) |
| Running the game | Each player's own PC |
| Carrying button presses between them | RetroArch's public relays |

- **Same game:** compared by SHA-256 of the contents, so zipped and unzipped copies match. grev.dad
  receives the game's title and fingerprint, never the file or its path.
- **Same core:** both consoles move to libretro's newest build first, then compare fingerprints.
- **Private rooms:** RetroArch normally shares a room's code by putting it on a public list, with the
  player's address. Grevstation turns that off and reads the code itself, through a small local bridge
  between RetroArch and the relay (`RetroArchRelayBridge`). The other player's RetroArch and the relay
  can still see a player's address, as with any online game.
- **Only known relays:** a room code from a friend can only ever lead to one of RetroArch's own relays.
- **Settings and saves:** online settings apply to that one run. The host plays on their own save. The
  guest plays on a temporary copy, so their own saves aren't touched. Quick resume is off online.

An invite lasts 10 minutes. Leaving the waiting screen withdraws it.

## Testing

`tests/PlayTogether` covers matching, settings, invites and the bridge against a stand-in relay. Add
`-- --live` to also open a real room on RetroArch's nearest relay and pass data through it. That part
isn't run in CI, so a relay being down can't fail a build.

## Check on two PCs before release

Use two internet connections if possible (one PC on a phone hotspot works), with two linked friends.

- [ ] Invite, accept, and both games open and stay in step for 10 minutes.
- [ ] Both controllers work, one per player.
- [ ] Not now, Cancel while waiting, and no answer each say so on the other PC.
- [ ] A friend without the game, or with another version, gets a clear message.
- [ ] Closing the game on either PC returns both to Grevstation cleanly.
- [ ] The guest's own save for that game is unchanged afterwards.
- [ ] The room is not on RetroArch's public netplay list.

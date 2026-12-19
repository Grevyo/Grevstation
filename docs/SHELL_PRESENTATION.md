# Shell presentation and motion

Grevstation owns startup and route motion at the permanent shell boundary. Individual pages do not
create extra windows or independent transition systems.

## Startup intro

The startup sequence is a programmed WPF surface, not a video dependency. It presents the Grev
mark and name while normal local data/profile startup continues behind it, blocks accidental input,
then restores controller focus to the active route. Theme & Motion includes a controller-accessible
preview action.

The intro (`MainWindow.StartupIntro.cs`) runs ten seconds and any button or key skips it:

- **Build-up (0-6 s).** A core of light beats like a heart, lub-dub, from resting to racing
  (`IntroSoundtrack.BeatSeconds`/`DubSeconds`). On every beat the whole scene swells, thuds and
  glows and a ring lands on the core. Energy wisps sweep in one by one and orbit on tilted paths,
  spinning faster and tightening; warp streaks and a tremble take over near the end.
- **Suck-out (6 s).** Everything collapses into a point for a beat of near silence.
- **Burst (6.15 s).** An accent-coloured bloom (never a white screen), two soft shockwaves,
  soft-edged rays, the wisps flung outward and the logo bursting out of the core.
- **Name (6.5 s).** GREVSTATION spells out with a soft accent glow, the announcer shouts it, a
  glint crosses inside the letters, then the accent bar and tagline land and it fades into the shell.

Sound and picture are locked together: `ShellFeedbackPlayer.PrepareIntroAsync` renders the
soundtrack (`IntroSoundtrack`, synthesised, no audio assets) with the announcer mixed in at
`IntroSoundtrack.VoiceSeconds`, caches it, and waits until Windows has opened it. The intro then
starts the sound and begins every animation from the sound's actual position (negative
`BeginTime`s), so a slow start never pulls them apart. The announcer (`IntroVoice`) is the PC's
own Windows speech voice, shouted, doubled into a small gang and given a little saturation and a
stadium echo; with no voice installed the intro simply has no announcer. Settings → Audio switches
the Startup sound and the Intro voice independently.

## Screen transitions

Normal forward, back and reset route changes fade and move the incoming route over roughly 300 ms.
Same-route action-menu history is excluded so modal controller interactions remain immediate.
Settings hub/detail changes use the same enabled preference.

Both startup intro and screen transitions default to enabled and can be switched independently in
Settings → Theme & Motion. Preferences are machine-wide because the intro runs before a Primary
GrevID is selected. They are persisted atomically in `Data\Presentation\shell-motion.json`.

Disabling transitions immediately clears any active route animation. Disabling the intro applies to
the next Grevstation launch; Preview startup intro remains available without changing that choice.

## Performance rules

Grevstation sits on screen for hours at 4K, so decoration must cost almost nothing:

- **One ambient clock.** The glows, grid drift and dots all move on a single 20 fps
  `DispatcherTimer` at Background priority (`MainWindow.ShellPresentation.cs`). It stops whenever
  the window is not active or visible. Never use `RepeatBehavior.Forever` or
  `CompositionTarget.Rendering` for idle decoration: either one makes WPF redraw the whole window
  at the display's refresh rate forever.
- **No layer opacity on big surfaces.** Bake alpha into brush colours. `Opacity` on a full-screen
  panel, or `PushOpacity` per shape (the dot field used to do this 90 times a frame), makes the GPU
  paint off-screen layers every frame.
- **Images at display size, cached.** `AppArtworkFactory` and `ImageFileLoader` decode at the size
  an image is drawn and keep the frozen result. Never decode artwork at full size for a tile.
- **Big lists in stages.** My Games builds the first 48 tiles at once and the rest in Background
  batches. Cover art loads on a worker thread, only for tiles within a screen of the viewport, and
  is released beyond three screens (`InstalledLibraryView.GameArt.cs`).
- **Stall log.** Any UI-thread work over 250 ms is written, with the method that ran, to
  `Logs\grevstation-ui-stalls.log` (`Presentation/UiStallLog.cs`).

Measured on an RTX 3070 at 4K with a 1,429-game library, 0.32.0 compared with 0.33.0: idle GPU
went from 88-97% to about 14%, and memory after opening My Games from 2.8 GB to 325 MB.

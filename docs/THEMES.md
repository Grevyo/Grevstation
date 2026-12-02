# Grevstation themes

A theme is the whole look of Grevstation: its colours, font, window background and the layout of
Home (see "Home layouts" below). The colour part is the shell's chrome palette: ten colors that the shared styles already draw from
everywhere in the app - the base `Button` style, `SharpTileButtonStyle` (every tile),
`ShellModalCardStyle` (every modal card), role badges (Admin/Standard/Guest) and the window
background. A theme does not touch per-app or per-GrevID dashboard tile artwork/colors; those
remain their own override layer as already documented in `DASHBOARD_PRESENTATION.md` (shipped
fallback -> active theme -> GrevID override). Theme work is scoped by the contract in
`ARCHITECTURE.md`'s "Theme contract" section - presentation only, never navigation or process
logic.

## The ten theme colors

`WindowBackground`, `CardBackground`, `CardBorder`, `Surface`, `SurfaceHover`, `Accent`, `Muted`,
`AdminRole`, `StandardRole`, `GuestRole`. Each is a 6-digit hex color. `ThemeDefinition.Validate()`
enforces the format and a 60-character name limit, and is called before any theme is applied or
saved.

## How theming actually re-colors the shell live

The ten colors are Application-level resources (`App.xaml`), and every shared style references
them with `DynamicResource` rather than `StaticResource` specifically so `ThemeApplier.Apply`
can replace them at any time - including while the shell is already running - and have every
element using them re-color immediately, whether it is already on screen or drawn afterward.
`ThemeApplier` never mutates an existing brush's `Color`; each call swaps in a fresh
`SolidColorBrush`, which sidesteps any question of whether a previous brush was frozen.

Every XAML-declared occurrence of the shell's card/section surface (`#11151E` background,
paired with either `#2B3344` or `#3A465F` border - previously two near-duplicate borders, now
both `CardBorderBrush`) and the base button's resting border (`#343D51`) has been swept to these
same `DynamicResource` keys across every view, not just the shared styles - that duplication was
itself a consistency gap independent of theming, and fixing it made both problems disappear
together. The same duplication turned up again in a second, invisible-to-the-first-guard spelling
- `Color.FromRgb(r, g, b)` instead of a hex string - across another 27 sites; those are unified
too, with the CI guard extended to catch both spellings.

Colors declared directly in code-behind (`FindResource(...)` used once to set a
`Background`/`Foreground` at construction time, rather than a live `DynamicResource` binding) do
not re-color until that surface is next rebuilt. For most surfaces (per-item cards in lists like
Friends, Running Apps, Admin Console, the Grev Overlay's own render methods) that rebuild
constantly during normal use, so this is a non-issue in practice. It does matter for chrome built
once and kept for the app's whole lifetime - the volume/Wi-Fi/Bluetooth quick-control flyouts in
the persistent header, and the Grev.dad account panel on the Profile Edit page - and those now use
`SetResourceReference` instead, which is the code-behind equivalent of `DynamicResource`: it keeps
the property live for as long as the element exists rather than reading the resource once.

## Home layouts

`ThemeDefinition.Layout` (a `ThemeLayout`, in `Presentation/ThemeLayout.cs`) controls how Home is
arranged. It is optional: a theme without one, including every theme saved before layouts
existed, uses `ThemeLayout.Classic`, which is the original Home exactly (stacked rows of
285 × 145 tiles, 8 px spacing, square corners).

| Setting | Values |
| --- | --- |
| Sections | Stacked rows · One row (every section joined) · Tabs across the top · Blades down the side |
| Tiles flow | Scrolling row · Wrapping grid |
| Shape | Wide · Square · Channel (4:3) · Circle |
| Size / corners / spacing | 60–160 % · 0–60 px · 0–40 px |
| Position | Top · Centre · Bottom (row layouts that do not scroll vertically) |
| Focus | Lift & glow · Grow · Outline only (also used by every other tile in the shell) |
| Toggles | Tile labels, section headings, welcome, focused-title line, System dock, clock |
| Font | Segoe UI, Segoe UI Light/Semibold, Bahnschrift, Trebuchet MS, Verdana, Georgia |
| Background | Solid · Glow · Gradient · Grid, with its own glow colour. **Grid** is the grev.dad look: a glow from the top, a faint accent grid that drifts slowly, drifting dots (`AmbientDotField`), a vignette, square shared panels with a hard offset shadow and an accent line under the header. The drift and dots follow Settings › Theme & Motion › Ambient background and pause while Grevstation is behind a game; the grid itself always shows. |

Turning tile labels off shows tiles as icons and always shows the focused tile's name as a large
title, so nothing becomes anonymous. The System dock moves the System tiles into a bottom bar as
small round buttons; the dock shows the focused one's name. Themes also carry `Text` and
`ButtonText` colours (white by default) so light themes stay readable, and the persistent header
uses the card colour.

`DashboardView.Layout.cs` applies a layout without changing any tile, handler or data: it moves
sections between a vertical stack, one horizontal row, tabs or blades, swaps carousels between
scrolling and wrapping, resizes tiles and re-renders their artwork for the new size. It listens to
`ThemeApplier.LayoutApplied`, so the Theme Creator's live preview and a saved theme behave the same.

### Console-style starting points

Seven built-in themes evoke familiar console homes (layout and colours only; no console maker's
artwork, logos or sounds): **PS5 Style** and **PS4 Style** (one row of square icons, focused title,
grow on focus), **Xbox 360 Blades** (side blades, grid), **Xbox 360 Tabs** (tabs across the top,
light, grid), **Xbox One Style** (square tile grid), **Wii Style** (light rounded channels, dock
and clock) and **Switch Style** (large centred row, outline focus, dock and clock). Like every
built-in they can't be overwritten: pick one, change anything, and **Save as New Theme** to make it
your own. All of them pass the contrast checks (`tests/Themes`).

## Theme Creator layout editor

The Theme Creator has a **Home Layout** panel of controller-friendly buttons (A cycles a setting,
− / + step numbers) next to a live miniature of Home (`ThemeLayoutPreview`), and a **Colours**
panel with every colour: accent, window background, background glow, text, muted text, button,
button hover, button text, card background, card border and the three role badges.

## Built-in themes

`ThemeCatalog.BuiltIn` ships the four colour themes below plus the seven console-style themes above: **Grev Default** (matches grev.dad: the
site's palette - background `#080A0D`, panels `#101318`, accent `#7D93FF`, text `#F3F5F8` - with the
Grid background and the classic 285 × 145 square tiles; themes saved before layouts existed still use
the Classic layout), **Twilight Violet**, **Ember** and **Forest**. Built-in themes can never be edited
or deleted; `ThemeService.SaveCustomThemeAsync`/`DeleteCustomThemeAsync` refuse a built-in id
outright. Grev Default is the fallback whenever the active theme id is missing, corrupt, or was
deleted.

## Storage

Themes have two ownership levels. An Admin controls the machine default, used by Guest and every
GrevID that has not selected an override. Each GrevID can then choose or create a private profile
theme without changing another user's shell. A GrevID's gallery also lists the Admin's machine
custom themes, so a theme made for the household can be picked by anyone; from a profile they can
be selected but never saved over or deleted. If a profile's chosen theme is later deleted, that
profile falls back to the machine default (not straight to Grev Default). The machine active id lives at
`Data/Presentation/active-theme.json`, while a profile override and its private custom themes live
under `Profiles/<GrevID>/Themes`. Machine custom themes remain under the reserved root `Themes`
folder. Clearing a profile override immediately returns that user to the current machine default.
A theme file that fails to parse or validate is skipped rather than breaking the whole theme list.

## Theme Creator

Settings > Theme & Motion > Manage Themes opens the Theme Creator (`Route.ThemeCreator`). It
shows every built-in and custom theme in the current machine/profile scope as a gallery tile;
selecting one makes it active for that scope immediately. Admins can switch to the machine-default
scope, while normal users can only change their own GrevID. Below the gallery, an editor exposes
six of the ten colors for direct editing
(Accent, Surface, Surface Hover, Window Background, Card Background, Muted Text) plus the theme's
name; Card Border and the three role colors carry over unchanged from whichever theme editing
started from, keeping the editor small while every save still produces a fully valid
`ThemeDefinition`.

Editing previews live across the *entire* shell, not just the Theme Creator's own preview panel -
color fields call `ThemeApplier.Apply` on every change. Nothing is persisted until an explicit
save: leaving the Theme Creator without saving re-applies whatever was actually active before it
opened, the same way closing a document without saving discards edits. This happens for every
way out (B, the shell Back button, Return Home), because it is driven by the route change rather
than by one button. Opening Import and coming back keeps the current draft. "New Theme" starts a fresh
unsaved draft from the current edit; "Save Theme" overwrites the custom theme being edited in
place; "Save as New Theme" always mints a new theme; "Delete This Theme" requires pressing twice
(the same two-step shape as App Killer's Force Close) and is hidden for built-ins.

Each of the six editable fields also shows a row of ten quick-pick preset swatches - the same
"click a swatch instead of typing a hex code" convention already used by Dashboard tile artwork,
game tile colors and profile presets elsewhere in the app - so building a theme never requires
knowing a hex code, while an "Enter Hex" button on every field still reaches exact colors through
the existing controller-first `ControllerQwertyKeyboard` overlay (also used for the theme name).
No separate color-picker input surface was introduced.

## Contrast warnings

`ThemeDefinition.GetContrastWarnings()` checks the color pairs that actually carry text or a
focus ring - button text (a fixed white) against Surface/Surface Hover, Muted text against Window
Background/Card Background, and Accent against Card Background - using the same WCAG relative-
luminance contrast ratio browsers use for accessibility checks. All four built-in themes clear it
comfortably (lowest ratio ~6.5:1 against a 3.0:1 floor).

This is advisory, never a save-blocking rule: a deliberately low-contrast, moody theme is a
legitimate choice, so a low ratio never prevents a save. It shows live as the color fields are
edited (so a problem is visible before you commit to it) and again in the status line after
saving, so it can't be missed by looking away from the warning text at the exact moment of saving.

## Export and import

"Export This Theme" writes whatever is currently being edited - saved or not - to a standalone
`<name>.theme.json` file under the machine's `Downloads` folder (re-exporting the same theme names
a fresh timestamped file rather than silently overwriting the previous export). "Import Theme"
opens a controller-first file browser (`Route.ThemeFilePicker`, mirroring the existing game/photo
file pickers) filtered to `.json` files, defaulting to Downloads; the selected file is validated
and loaded into the editor as a new, unsaved draft - exactly like "New Theme" - so an import can
never silently overwrite an existing saved theme or become active without an explicit Save.

This is theme sharing the same way custom theme storage already was: each theme is one JSON file
copyable between machines by hand. Export/Import just removes needing a file manager to do that
copy.

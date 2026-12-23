# ModSettings: development notes

How the Mods tab is built and how to work on it. For players, see [README.md](README.md).

This repo holds two projects:
- `ModSettings.csproj` (repo root): the plugin, installed to `BepInEx/plugins/ModSettings/`.
- `ModSwitch/`: a BepInEx preloader patcher, installed to `BepInEx/patchers/ModSwitch/`, that applies the on/off
  switches at the next launch. It shares `ModSwitch/SwitchState.cs` with the plugin.

## Screenshots

These show an earlier version. The list now has one line per mod unless you turn Compact view off, and the settings popup
fills most of the screen, with two columns and an eye button.

<img src="docs/mods-tab.webp" alt="The Mods tab in the Settings window" width="600">

The Mods tab: one card per installed mod, with its version and description. The checkbox turns a mod on or off.
Mods that are off are greyed out with an "off" tag, and Configure opens that mod's settings.

<img src="docs/settings-popup.webp" alt="First Person settings popup" width="600">

A mod's settings popup, grouped into Settings and Keybinds. Each setting gets a control that matches its type: a
toggle for on/off values, a slider with a box you can type into for numbers, and a dropdown for choices.

<img src="docs/keybinds-popup.webp" alt="Game Hotkeys settings popup" width="600">

Keybinds: click the button beside a name, then press the new key (Esc cancels). While you're picking a key, the game and
other mods ignore it.

## The Mods tab

- **Mods page** (built on the tab's first click, not on every window open): one card per BepInEx plugin, framed
  like the Audio/Visual page's panels: `[on/off] [Name  vX  status] ..... (Configure)`, text kept inside the frame
  (it shrinks to fit). Configure (a copy of the Graphics "Default" button) opens the settings popup; it's faded
  unless the mod is on and running, and absent when the mod has nothing editable here.
- **Order and filter**: two dropdowns over the list. Sort: Alphabetical, or Recent (the most recently configured first: the
  last change in its settings popup; mods never configured follow, by name). Show: All, Enabled or Disabled (by the checkbox,
  i.e. what the next launch will load). Both are remembered, as are the configuration times (`Order`, `Show` and `Last
  configured` in `sodmods.modsettings.cfg`, kept out of Mod Settings' own popup). With Recent, closing a popup after a change
  moves that mod to the top. A card whose
  checkbox changes stays until the list is rebuilt (the next choice or visit).
- **Compact view**, on Mod Settings' own card (`Compact view` in `sodmods.modsettings.cfg`), is on by default. Off, the
  cards are taller and show a description under the name: from a Thunderstore `manifest.json` next to the DLL, else the
  DLL's `[AssemblyDescription]`, else a built-in line for popular mods (`Switches.KnownDescriptions`), else the settings
  count.
- **Settings popup**: a copy of the Hotkeys popup, enlarged to most of the screen, with the mod's settings in a scrolling
  list of two columns. Each config section gets a column with a header; from the third on, they go under whichever column
  is shorter. Single-section mods are split into Settings / Keybinds; with only one of those there's no header, and the
  settings are spread over both columns. On a narrow screen (a small window: two columns would leave rows under 360 units
  wide, where a slider shrinks to nothing) the list has one column.
- **Reset to default**: a row whose value isn't the setting's default (`BoxedValue` vs `DefaultValue`) shows the game's reset
  arrow (`BtnDWDragonsOptionsResetUp`, orange `...ResetHighlight` under the mouse, from the Options sprite sheet) between its
  name and its control. A click puts the default back; the arrow goes as soon as the value is the default again, however it
  got there (dragging the slider back: within half a step of the default it snaps to it; typing; F1; the mod itself). Each
  row is a `SettingRow` (`Rows.cs`) with a `Show` that puts the value in its control and `Refresh()` (Show + the arrow), run
  after every change: ours, and anyone's through the popup's mod's `ConfigFile.SettingChanged`, which the popup follows while
  it's open.
- **The eye** in the popup's top left corner hides both windows' backgrounds and the dimming behind them, to watch the game
  while changing what it looks like. The settings, the eye, the X and the scrollbar stay; clicks still don't reach the game.
  Each mod's popup remembers its own state, also after a restart (`BepInEx/config/sodmods.modsettings.cfg`).
- **Only the setting being changed**: while a slider is held, everything else goes (the other settings, the X, the eye, the
  scrollbar, both backgrounds and the dimming) and comes back when the mouse button is released. A toggle or stepper does the
  same from its click until the mouse leaves it, so it can be switched back and forth meanwhile. Keybind buttons and dropdowns
  don't (`Focus.cs`).
- **Controls by type**, right of the setting's name: bool -> toggle button; KeyCode / KeyboardShortcut -> a button with the
  key: click it, then press another (Esc cancels); float, or int with a range -> the Music slider + a typed override box
  (digits only; may exceed the slider range, only the entry's AcceptableValueRange applies); enum -> the Graphics-style
  dropdown, which opens upwards where there's no room below; unbounded int -> click stepper (left half -, right half +).
  Strings, dictionaries etc. are left to ConfigurationManager (F1). Every change is saved at once, also for mods whose
  settings go through Config Tweaks.
- **Scrolling**: wheel (camera zoom blocked meanwhile), drag anywhere, touch, native scrollbar whose arrows step one
  row.
- **InputGuard**: while a value box has focus or a key capture runs, game actions and other mods' hotkeys are
  suppressed.
- **On/off switches**: the checkbox on each card takes effect at once: it's saved to the switch file, which
  ModSwitch applies at the next launch, and mods that implement the runtime hooks (below) switch right away. While
  anything waits for a restart, the list gets shorter to make room for a line under it, "Restart required: X turns
  off", with a Restart button (below). Cards show "off/on after restart" in gold, "needs X" in orange when a
  dependency is off, "off" / "not loaded, needs X" in grey.
  Unticking a plugin another one needs, or ticking one whose dependency is off, asks first (game dialog).
  Mod Settings' own card has no checkbox: without this tab you couldn't turn it back on.
- **Next to other mods' tabs**: ours goes under the last tab, and more than four are flattened a little to fit. If
  another mod has a "Mods" tab (UIExpansionLibrary does), ours is called "Mod Settings". Our objects have names of
  their own (`TglTabModSettings`, `TabPageModSettings`): that library uses `TglTabMods` / `TabPageMods`, and while ours
  did too, whichever page came first was taken for the other's.

Files: `ModsTab.cs` (window integration, patches, popup), `Restarter.cs` and `Restart/` (the Restart button), `Lists.cs` (scrolling list builder), `ModCards.cs` (the
Mods page), `Settings.cs` (our own settings), `Rows.cs` (setting rows, clicks, key capture), `Switches.cs` (plugin scan, switch file, dependencies),
`SeeThrough.cs` (the eye), `Focus.cs` (only the setting being changed), `Dialog.cs` (Yes/No game dialog), `InputGuard.cs`. `PROTOTYPE.md` records how each piece was found live and every
gotcha (cached radio groups, offset colliders, hidden templates, NGUI wheel scale...).

## The Restart button
Restarts the game, with a small "Restarting the game" window in the middle of the screen meanwhile. The game allows one
copy of itself at a time (Unity's "force single instance"), so a new one can't load behind the old one; a small program
bridges the gap instead:

1. When the Restart button appears, the game draws a "Restarting the game" picture without showing it, and starts
   `SoDRestart.exe`, which waits without a window. If the game closes without a restart, so does that.
2. On the click, `SoDRestart.exe` shows the picture, with three moving dots, in an ordinary window on the game's screen.
   Only then does the game hide its own window (about 0.1 s after the click) and quit, so if this fails the game carries
   on and says so.
3. The game quits normally, out of sight: its quit handlers run (leaves the multiplayer room, saves coins). It ends right
   after them, before Unity's teardown, where the modded game tends to crash. If it hangs, it's ended after 10 s.
4. `SoDRestart.exe` starts the game again with the same command line and folder, and leaves 0.3 s after the new game's
   window is up. A windowed game comes back where it was.

It needs no launcher or script. The new game starts at the login screen. On the laptop under Wine the small window is
up for about 8-9 s (1.3 s of quitting, then Wine and Unity starting) and the login screen comes ~13 s after that.

Known issue: now and then (2 of 28 measured restarts under Wine) the game's startup logo stays nearly invisible until the
login screen. It's only the logo; the cause and what's left to try are in `PROTOTYPE.md`.

- `Restart/restart.c` is the program, `Restart/build.sh` builds it (32-bit, with the workspace's Zig). The built
  `SoDRestart.exe` is committed and embedded in `ModSettings.dll`, which puts it in `BepInEx/cache/ModSettings/` when
  it's needed. `restart.log` there says when each step happened.
- Its environment is the game's without `DOORSTOP_*`: BepInEx's loader marks the environment so programs the game
  starts aren't modded, and with those marks the game would come back without mods.
- Tested under Wine, borderless. Windowed and the two error messages (the program can't start; the new game dies while
  starting) worked too, but were last tried before the game hid its window on the click. Not yet tested on Windows, where
  it's an unsigned program a virus scanner might question.

## Runtime switch hooks (for mod authors)
A plugin can be turned on/off from the Mods tab without a restart if its `BaseUnityPlugin` class has both of these
(any visibility, no parameters, returning void; found by name, so no reference to ModSettings is needed):

```csharp
private void OnModDisable() { harmony.UnpatchSelf(); enabled = false; /* + undo whatever else the mod changed */ }
private void OnModEnable()  { enabled = true; harmony.PatchAll();     /* + redo it */ }
```

- Contract: after `OnModDisable` the game should behave as if the mod weren't loaded (patches removed, Update and
  coroutines stopped, threads/listeners closed, game state it changed restored); `OnModEnable` reverses that. They
  are only called while the plugin is loaded, and `OnModEnable` only after `OnModDisable` in the same session.
- Order follows hard dependencies: a mod is switched off only once nothing running needs it, and on only once
  everything it needs runs. If a hook throws, it's logged and that switch waits for the next launch.
- The switch file is written either way, so the choice persists: ModSwitch renames the DLL at the next launch.
- Without both hooks, a switch always waits for the next launch. A plugin that's off at launch isn't loaded, so
  turning it on always needs a restart.
- Implemented by GameHotkeys, FastWindows and SodDev.

## ModSwitch (preloader patcher)
Applies the Mods tab's on/off switches. BepInEx 5 can't unload a plugin and Wine locks a loaded DLL, so a switch
only takes effect at launch: ModSwitch's `Initialize()` runs before the Chainloader scans `BepInEx/plugins`. It
renames `Foo.dll` -> `Foo.dll.disabled` (the Chainloader only loads `*.dll`) for the plugins listed in
`BepInEx/config/sodmods.modswitch.json`, and back for every other plugin file. Results go to `LogOutput.log` under
`[ModSwitch]`.

- The switch file lists GUIDs (plus name and relative path, for humans); a hand-written entry can be just the GUID
  string. No file = nothing is managed (manual renames are left alone); with a file, it's the truth for every
  plugin DLL. Delete it to stop managing.
- Works per file, matched by the `[BepInPlugin]` GUIDs read with Cecil (a file holding several plugins is off if
  any of them is). Libraries/native DLLs are never touched, nor `sodmods.modsettings`.
- Never destroys files: if both `Foo.dll` and `Foo.dll.disabled` exist it warns and leaves them; any error leaves
  that file (or, for a bad switch file, everything) as it is.
- `ModSwitch/SwitchState.cs` (file format + metadata reader) is compiled into both projects. It must not touch
  UnityEngine or `Chainloader`: loading either from the preloader would load `UnityEngine.CoreModule` before BepInEx
  patches it.

## Working on it live

No restarts needed while iterating (tools: the SodDev repo's `sod`):

1. `sod restart mods-tab` (or play normally and open Settings > Mods).
2. Edit `*.cs`, then `sod reload ModSettings`: builds and hot-swaps the DLL into the running game;
   `HotReload.Run()` -> `ModsTab.Install()` unpatches the previous version, tears down its UI and rebuilds it.
3. Inspect with `sod tree <path>`, `sod eval '...'`, `sod shot`. To open a mod's popup from the shell:
   `AppDomain.CurrentDomain.GetAssemblies().Last(a => a.GetName().Name == "ModSettings")` -> type
   `SoDMods.ModSettings.ModsTab` -> non-public static `OpenModal(UiOptions, PluginInfo)`.
4. To keep the change: `sod restart` deploys every changed plugin and brings the game back to the last scenario.
   ModSwitch changes always need it (the preloader can't be hot-swapped).

The Settings window is destroyed on close and recreated on open (FastWindows keeps it instead); everything is
built per window from a `UiOptions.Initialize` postfix. Templates come from the open window
(`Anchor-Center/TabPageGameplay`, `TabPageAudioVisual/...`).

## Build and install
Builds inside the SoDOff workspace (`/mnt/shared/SoDOff`): `Directory.Build.props` references the game, Unity and
BepInEx assemblies there. Install with `sod restart` (deploys every changed plugin and relaunches the dev client),
or `/mnt/shared/SoDOff/client-mods/SodDev/deploy.sh ModSettings ModSwitch` while the game is closed.

## Roadmap

### Hotkey conflict warnings
- **Collect bindings** from every plugin's config: all `KeyCode` and `KeyboardShortcut` entries, via
  `Chainloader.PluginInfos[*].Instance.Config`. Add the game's own keys: GameHotkeys' `[Hotkeys]` entries already
  mirror the Hotkeys screen. Without GameHotkeys, read the KAInput registry: `KAInput.pInstance` private
  `mRegInputs` -> `GameInput.pModifiers` keyboard `InputInfo._KeyCode` / `_KeyName` (see GameHotkeys'
  `Hotkeys.cs` for parsing key names like "left shift").
- **A conflict** is the same `KeyCode` (for shortcuts: same main key + modifiers) bound in two or more places. Many
  game keys are context-dependent (E = Glide only while airborne), so show it as a warning, not an error. Known
  case: **E** = game Glide (`Soar`) + FirstPerson `GeneralInteract` (+ HotkeyExpansion's flight suit if installed).
- **UI**: in the popup, tint a conflicting key row's value (UILabel color, orange) and append the other owners,
  e.g. "E  (also: Glide, game)". Avoid unusual glyphs; the game font may not have them. On the card, append
  "(N key conflicts)". Recompute when any key entry changes: subscribe to each plugin's `ConfigFile.SettingChanged`
  (the popup already follows its own mod's, see `Rows.Watch`).
- Optional: a "Controls" overview listing every binding grouped by key. This is the step toward replacing the
  static Hotkeys picture, whose labels still show the default keys.

### Setting descriptions and reset to default
- **Descriptions** come from `ConfigEntryBase.Description.Description`. Options, best first: (a) a description
  strip at the bottom of the popup showing the hovered row's description (poll `UICamera.hoveredObject` in a small
  Update, or patch hover on our rows); (b) a second, smaller line under each row's label (needs taller rows: grid
  `cellHeight`); (c) game tooltips. `KAWidget._TooltipInfo` is keyed on string-table IDs (`_Text._ID != 0`), so (c)
  likely needs custom work.
- **Reset to default**: done per row (see "Reset to default" above). Still to do: "Reset all" in the popup header.

### Known gaps
- Strings, dictionaries and other complex types are only editable in F1. Unbounded ints use the click stepper.
- The game's Hotkeys picture still shows default keys after a remap (see the hotkey conflicts item).

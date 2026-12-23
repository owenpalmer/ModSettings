# Mods tab — live prototype log

Built live in the running game through SodDev, then called DevBridge (`sod eval`), verified on screen step by step.
Each section is proven code + what we learned. This becomes the ModSettings plugin.

## Settings window anatomy (PfUiOptions, class UiOptions : KAUI)
- `Anchor-Center/Tabs/` — 3 `KAToggleButton` tabs at x=-282, y=191 (Audio/Visual), 110 (Gameplay),
  29 (Account): 81 px apart. `_Grouped = true` (radio group = siblings under `Tabs`).
- `Anchor-Center/TabPage{Gameplay,Account,AudioVisual}` — page GameObjects; `UiOptions.ToggleSettingsTab`
  just `SetActive`s them. Fields `TabPageGameplay/Account/AudioVisual` are public.
- Gameplay page content: `UiSettingMenu/KAUIMenu` (class `UiSettingsMenu : KAUIMenu`, UIPanel d51,
  SoftClip region 600x434, `KAUIDraggablePanel` for scrolling) -> `MenuGrid` (`KAUIMenuGrid`, 2 columns,
  300x90 cells). Items come from templates via `DuplicateWidget(template)` + `AddWidget(w)`.
  Templates live (inactive) directly under the page: `BtnSettingsTemplate` (KAButton 280x66), `BtnMMO`
  etc. (KAToggleButton 280x66).
- Click flow: NGUI -> `KAUI.OnClick(widget)` on the window -> `widget.OnClick()` (a toggle's own
  OnClick does its SetChecked). `UiOptions.OnClick` calls `base.OnClick` first.
- New KAWidgets under a KAUI self-register on Start (`mUI.AddWidget(this)`), so clones get clicks.
  GOTCHA: that hand-off is the UI camera's (`KAUICamera.NotifyEvent` → `pEvents.ProcessClickEvent`), and it
  consumes the event: a `UIEventListener` on a window's widget (clone or not) never hears a real click, though
  `go.SendMessage("OnClick")` from `sod eval` reaches it (a test that lies). Take the click in a postfix on the
  window's `OnClick`, and test by invoking `NotifyEvent` on the UI camera. Widgets under no KAUI get plain NGUI
  events (`UIEventListener` works).

## Step 1 — Mods tab (works)
```csharp
var tabs = Find("PfUiOptions/Anchor-Center/Tabs").transform;
var src = tabs.Find("TglTabAccount").gameObject;
var modsTab = Object.Instantiate(src, tabs);
modsTab.name = "TglTabMods";
modsTab.transform.localPosition = new Vector3(-282, -52, src.transform.localPosition.z);
modsTab.GetComponent<KAWidget>().SetText("Mods");
// GOTCHA: each tab caches its sibling list (KAToggleButton.mToggleButtons) on first use; tabs that
// cached it before we existed never uncheck us. Clear it on all siblings after adding the tab.
foreach (var t in tabs.GetComponentsInChildren<KAToggleButton>(true)) Set(t, "mToggleButtons", null);
```

## Step 2 — Mods page + switching (works)
```csharp
var page = new GameObject("TabPageMods");
page.layer = gameplayPage.layer;                    // NGUI renders by layer
page.transform.SetParent(anchorCenter, false);
page.SetActive(false);
var menuRoot = Object.Instantiate(gameplayPage.Find("UiSettingMenu").gameObject, page.transform);
var menu = menuRoot.GetComponentInChildren<UiSettingsMenu>(true);
menu._SettingOptions = new UiSettingsMenu.SettingOption[0];
// GOTCHA: an inactive, never-started clone has no registered items, so ClearItems() does nothing;
// destroy MenuGrid's cloned children directly.
// Add items once the page is visible (menu started):
var w = menu.DuplicateWidget(templateKAWidget, UIAnchor.Side.Center); w.name = "..."; w.SetText("...");
menu.AddWidget(w); w.SetVisibility(true);
```
Patches (Harmony):
- `UiOptions.OnClick` **postfix**: if `inWidget.name == "TglTabMods"` -> hide the 3 game pages, show ours.
  GOTCHA: a prefix that returns false skips `base.OnClick`, which is what calls the toggle's own
  OnClick, so the Mods tab never highlighted. Let the game handler run; act afterwards.
- `UiOptions.ToggleSettingsTab` postfix: hide our page.

## Step 3 — a toggle row bound to a real config entry (works)
`prototype/ModsRows.cs`: rows are the game's `BtnMMO` toggle template stretched to 580 px
(Background UISprite width, BoxCollider size, Label width 520 centred, icon hidden), in a one-column
grid (`maxPerLine = 1`, `cellWidth = 600`, MenuGrid x = 0). Click handling: `KAUIMenu.OnClick`
postfix, filtered to our menu instance. Writes `ConfigEntryBase.BoxedValue`; FirstPerson (via
ConfigTweaks) picked the change up immediately.

## Step 3b — survive window re-creation (works)
The Settings window is destroyed on close and re-instantiated from the prefab on open, so the tab must
be rebuilt per window: `UiOptions.Initialize` (private) postfix -> `ModsUi.Build(ui)`. All lookups are
per-window (`__instance.transform.Find(...)`), nothing static. See `prototype/ModsUi.cs`.
Inside REPL class definitions use `UnityEngine.Object` and `Dev.Set` (helpers are implicit only at top level).

## Step 5 — scrolling (works)
The cloned Gameplay menu never needed to scroll, so: no scrollbar, `scrollWheelFactor = 0`, and drags only
register on rows. Fixes (now in `Lists.cs`):
- NGUI `UIDragScrollView` on every row + an invisible `DragArea` widget/collider behind the rows (outside the
  moving list, in the parent panel so rows still win clicks); `KAUIMenu._AllowDrag = false` to avoid double drag.
- Wheel: this NGUI scales wheel deltas by the UI root's tiny world scale. Measured: factor 100 ~ 10 px/notch,
  400 ~ 33 px, 1200 ~ 127 px. `scrollWheelFactor = 800` ~ one 90 px row per notch.
- `KAInput.GetAxis("CameraZoom")` prefix returns 0 while our lists are visible (else the wheel also zooms the camera).
- Scrollbar: copy of `TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate/Options/Panel/VScrollBar`
  (KAScrollBar) in a non-clipped panel above the list; set `scroll.verticalScrollBar` and KAUIMenu's cached
  `mVerticalScrollbar`. Track/thumb heights + ArrowDown position resized to the list.

## Step 6 — mod list + settings modal (works)
- Mods page = one row per mod ("Name  vX  (N settings)"); mods with nothing editable are greyed/unclickable.
- Click -> modal: copy of `PfUiHotKeysPopUp` (UiHotkeys) with the `Grp*` keyboard groups destroyed; title via
  `Anchor-Center/TxtHeading`; its own 820x430 scrolling list (panel depth above the popup's d58). Opened like the
  game opens Hotkeys: `SetVisibility(true)` + `KAUI.SetExclusive(popup)`. Its BtnClose already works (UiHotkeys);
  a `UiHotkeys.SetVisibility` postfix deactivates our modal on hide, because KAUI visibility doesn't reach our
  list (separate KAUI).
- Clones are made under an inactive holder (`Lists.InstantiateInactive`) so no script Awakes/Starts before we
  strip parts. Template rows' tooltips ("Turn On") are cleared.

## Step 7 — native controls per type (works)
- **Numbers**: row = [name][`TabPageAudioVisual/PfUiAudioSettings/MusicGroup/Slider` copy][value box]. The
  slider track's pivot is Left; the template has a fixed `numberOfSteps` (reset to 0 for floats). NGUI fires
  `onChange` on the slider's first frame, so only write back when the slider moved away from the value's
  position (else typed values past the slider's end get clamped on every visit). Unbounded float range =
  0..NiceCeiling(4 x default), stable between visits.
- **Value box**: copy of the mobile chat `KAEditBox` (no chat handlers attached). Gotchas: its BoxCollider
  center is offset (-105) -> clicks missed it; its background is at depth -3 (under the row); restyled with
  the Graphics field sprite (`GraphicsGroupTemplate/TxtSetting/Background`); `KAEditBox` installs an
  `onValidate` that accepts anything, which makes NGUI skip built-in validation -> replace with ours.
- **Enums**: copy of `GraphicsGroupTemplate` (UiGraphicSettingItem; `Init()` gives close-on-Cancel/click-away).
  Gotchas: the template widget is hidden (SetVisibility(true) on the copy); `KeyCode` is an enum too (exclude);
  the dropdown's `_Template` points at the 120 px `OptionTemplate` outside the copy -> per-row widened copy;
  panels raised above our list; the new list/options show themselves in Start, so close it 2 frames later.
- **Input guard** (`InputGuard.cs`): while a value box has focus or a key capture runs, KAInput actions and
  `UnityEngine.Input` key/button reads return false (our own reads bypass; typing keeps editing/modifier keys).
  Capture holds the guard until the captured key is released.
- Slider/dropdown rows drop the button background (like the Audio/Visual page); toggles and key rows keep it.

## Step 8 — plugin on/off switches (works)
- **Checkbox**: copy of `TabPageGameplay/PfUINamesVisibilitySettings/BtnYourName/IcoCheckmark` (UISprite 32x32,
  `AniDWDragonsBaseTeammateSelectedSelected` = ticked, `...SelectedIdle` = empty circle). GOTCHA: widgets inside a
  closed popup come with `UISprite.enabled = false`; re-enable the copy or it never draws. It's a child of the row
  with its own BoxCollider + `UIEventListener.onClick` (NGUI only notifies the hit object, so the row's own click
  doesn't fire) + `UIDragScrollView`.
- **One font size for all rows**: labels use `Overflow.ShrinkContent` + `maxLineCount = 1`; read each label's
  `finalFontSize` (touch `printedSize` first to force processing) and set every row's `fontSize` to the minimum,
  floored at 20 so one long row doesn't shrink the rest.
- **Yes/No dialog**: `GameUtilities.DisplayGenericDB("PfKAUIGenericDB", text, title, null, "Yes", "No", null, null,
  inDestroyOnClick: true)`, as UiOptions does for the MMO toggle, answered through `KAUIGenericDB.OnMessageReceived`
  (string = the button's message). GOTCHA: the game's way is `SendMessage` to a receiver GameObject, but
  `AddComponent<OurMonoBehaviour>()` returns null after a hot reload (Unity resolves script classes by assembly +
  class name, and every reload is another "ModSettings" assembly), so the dialog crashed. It stacks fine over the
  Settings window and our modal. Press its buttons from the shell: `db.OnClick(<child KAWidget "YesBtn"/"NoBtn">)`.
- **Apply button**: copy of `TabPageAudioVisual/PfUiGraphicSettings/BtnApply` in a bar under the (shortened) list.
  `KAWidget.mUI` isn't serialized and is found on Start, so the copy reports clicks to UiOptions (our OnClick
  postfix). GOTCHA: the original wears its disabled tint (grey, alpha 0.8), and enabling restores
  `UIWidget.pOrgColorTint`, which isn't serialized either, so the copy stayed grey; copy each widget's
  `pOrgColorTint` from the original. `SetDisabled(bool)` then greys/ungreys it like the game's.
- **Preloader side** (ModSwitch): a patcher must not load `UnityEngine.CoreModule` (BepInEx patches it later), so
  no `Chainloader.ToPluginInfo` there (Chainloader's types reference UnityEngine); read `[BepInPlugin]` with Cecil.
  GOTCHA: decoding `[BepInDependency(guid, DependencyFlags)]` needs the enum's definition, so give Cecil a resolver
  with `Paths.BepInExAssemblyDirectory`. Read DLLs from a `MemoryStream` copy so no handle blocks the rename.
- **Testing without the game**: a net472 console harness run under the prefix's wine-mono can call
  `Paths.SetExecutablePath` (internal; via reflection) on a scratch copy of `BepInEx/` and then `Patcher.Initialize()`.
- **Restarting**, first try (dropped): "Restart now" quit the game and play.sh relaunched it, first on exit
  code 42, then on a `relaunch.request` marker file because the dev client crashes on every quit (Mono GC fault in
  Unity's teardown after exceptions in the game's `SanctuaryPet.OnDestroy` -> `GlowManager`; see `Player.log` in
  the prefix's `AppData/LocalLow/JumpStart/SoD/`) and the crash replaces the exit code. It worked, but the
  relaunch took ~30 s with no window, so players couldn't tell.
- **Restarting**, now (`Restarter.cs`, README): `SoDRestart.exe` shows a small window meanwhile. What it took:
  - Two games can't overlap: `forceSingleInstance` is on in the game's PlayerSettings (`globalgamemanagers`).
  - GOTCHA: the crash on quit puts up Wine's crash box, and the process stays until it's closed. Unity's order is
    `wantsToQuit`, every `OnApplicationQuit`, `Application.quitting`, teardown: ending the process in `quitting` keeps
    the game's quit handlers and skips the crash (quitting went from 6 s to 1.3 s).
  - GOTCHA: `Process.Start` (Mono) lets the child inherit every handle, so SodDev's listening port stayed taken in the
    new game. `CreateProcess` with inheritance off instead.
  - The click takes effect at once because the slow parts happen when the button appears. Done on the click they took
    ~0.5 s: Mono looking up the process's own path 0.1 s, `CreateProcess` 0.1 s, the program until its window is up 0.24 s.
  - The picture: copies of the message box's label and panel under a `UIPanel` of their own on an unused layer, their
    `Start` called by hand, `UIPanel.Refresh()`, then `Camera.Render()` into a texture: all in one call, never on screen.
  - The new game's window shows the game's logo from its first moment. Moving that window has to be asynchronous
    (`SWP_ASYNCWINDOWPOS`): it doesn't answer while it loads.
  - GOTCHA, not fully solved: Unity's logo freezes at its first, nearly invisible frame when the game's window loses the
    focus while it plays, even for 12 ms (20 logged restarts: all 4 that lost it froze, none of the 16 that kept it).
    When our window closes, GNOME moves the focus from it to nothing and then to the game (`xprop -root -spy
    _NET_ACTIVE_WINDOW`), and Wine sometimes passes the step in between on to the game. Closing right as the game's window
    appears: 10 of 29 froze; 0.3 s later: 2 of 28; ordinary launches: 0 of 12. Who asks for the focus made no
    difference. Untested idea: a window that never takes the focus (`WS_EX_NOACTIVATE`, `SW_SHOWNOACTIVATE`), so the game
    gets it from nothing, as in an ordinary launch; on Windows the new game might then open behind other windows.
  - GOTCHA: a copied widget keeps the template's state. The Graphics "Default" button is disabled while the graphics
    settings are the defaults, so the Restart button came out grey and dead for those players; `Lists.CopyButton` sets
    `_State` back to `INTERACTIVE`.
  - To see what's on screen when: poll `xprop -root _NET_CLIENT_LIST_STACKING` and `xwininfo`; `ffmpeg -f x11grab
    -window_id` photographs one window, the small one too.
- **Other mods' tabs**: a `KAToggleButton` calls `OnChecked` when it's unchecked too, and UIExpansionLibrary shows its
  page on any `OnChecked` of its tab. So `ShowPage` checks our tab first and hides the other pages after.
- **Runtime hooks** (`OnModDisable`/`OnModEnable`, see README): tested with a throwaway plugin defined through
  DevBridge and registered by hand in `Chainloader.PluginInfos` (PluginInfo setters are internal: set them with
  `Traverse`; a plugin class compiled in memory gets no `Config`, so give it one). Live-off state is kept in a static
  set because the Mod objects are rebuilt every time the page opens.
- `play.sh` edits are safe while it runs (the editor replaces the file; bash keeps reading the old, deleted one),
  but they only apply from the next launch.

## Step 9 — the big popup: two columns, the eye (works)
- **Counting art**: the game counts what uses each sprite sheet and font (`AtlasManager`, `FontManager`) and unloads one at
  zero. A KAWidget or KAUI counts its parts in `Awake` and takes back whatever it has *then* in `OnDestroy`. GOTCHA: parts
  added in between (a card's frame, checkbox and description, a name label) were never counted, so every visit took some
  away; swapping a sprite's `atlas` does the same to the new sheet. The number boxes brought `PfUiLogInAtlas` (16 uses) to
  zero after a few popups, and the Graphics page's own dropdowns lost their frames until the next launch. `Lists.Count`
  every part added to something awake; for a swap, `AtlasManager.RemoveReference` / `AddReference`. To check: compare
  `AtlasManager.pAtlasData` / `FontManager.pFontData` counts before and after opening everything a few times.
- **The dimming**: `KAUI.SetExclusive(ui, colour)` ignores the colour while that window is already exclusive;
  `RemoveExclusive` first.
- **Widget events, again** (see "Click flow"): the number box's `UIEventListener.onSelect` never fired either, so a typed
  number only counted after Enter. `menu.pEvents.OnSelect` hears it.
- `UiHotkeys.OnClick` handles its X and drops every other click, so the scrollbar's arrows did nothing in the popup.
- **Closed dropdowns** still count towards what the list can scroll to (NGUI counts a clipped panel's whole area, whatever it
  shows): switch their `UIPanel` off while they're closed.
- **Config Tweaks**' entries (First Person) aren't BepInEx's: setting `BoxedValue` changes the mod's field but saves nothing.
  `Rows.Set` saves the file for those.
- The game has no eye picture, so `SeeThrough.DrawEye` draws one, from distances to its edges.
- Testing key capture by faking `Input.GetKeyDown` reaches every mod, past InputGuard: First Person switched itself on.

## Step 10 — one-line cards (works)
- **Low frames**: a sliced sprite's corners keep their size, and the panel frame's take 56 of its height, so on a 60-high
  card they met in a point at each end. Its transform is scaled to 0.6 and its size divided by that: small corners, same
  place.
- **Low buttons**: `UIWidget.height` does nothing, without a word, when `keepAspectRatio` is `BasedOnWidth`. The metal rim
  around the "Default" button (its `Frame` child) is like that, so only the face got lower. Set it to `Free` first.
- **Centring**: the frame's gold lines aren't centred in its rect (their middle is 5.6 above the rect's, 3.7 on a low card).
  To measure, photograph the UI enlarged without touching the window: `ScreenCapture.CaptureScreenshot(path, 3)`.
- **Changing a list's height**: setting `UIPanel.baseClipRegion` makes the scroll view re-apply its scrollbar's value to the
  new size, which moves the rows under the pointer. `Lists.SetHeight` puts them back, and `Lists.Reveal` then scrolls only
  as far as the clicked card needs.

## Step 11 — only the setting being changed; order and filter (works)
- **Hiding all but one row**: disabling the other `UIWidget`s keeps every place (the grid doesn't move) and NGUI skips the
  colliders of disabled widgets, so nothing hidden can be clicked. Do it after `KAUI.SetExclusive`: taking input focus again
  runs `UpdateVisibility`, which turns every widget of the popup's list back on.
- **A hidden window kept input focus** (found 2026-12-22 on the Windows PC: the Settings window wouldn't close and no UI
  answered). Escape closes the popup (its `_BackButtonName` is `BtnClose`), and it works while a toggle shows alone, since
  hiding only disables the X's widgets. `UiHotkeys.SetVisibility(false)` gave up the focus, then our postfix ended Focus,
  which re-applied the eye's look, i.e. `RemoveExclusive` + `SetExclusive(popup)` on the still-active popup, and only then
  deactivated it. KAUI's exclusive stack keeps inactive windows (it only purges destroyed ones), and `KAUICamera` sends
  clicks to `_GlobalExclusiveUI` and its children alone, so a hidden popup on top made every window deaf. GOTCHA:
  never call `SetExclusive` for a window that is closing or hidden. The close postfix deactivates first, ends Focus, and
  calls `RemoveExclusive` last; `SeeThrough.Apply` refuses a popup that isn't visible. To check a stuck game: read
  `KAUI.mExclusiveUIList` (private static) for an inactive entry; `KAUI.RemoveExclusive(thatWindow)` frees it.
- **Slider press/release**: `UISlider` listens with `UIEventListener.onPress` on its background and thumb, so ours can too.
  The release is watched with `Input.GetMouseButton(0)`; a toggle's hover with `UICamera.hoveredObject`.
- **A dropdown filled while its page is inactive** (a `KAUIMenu` that hasn't woken up) puts every option in its parent, all
  in one spot: the Mods page's dropdowns are built once the page is showing.
- **A `KAUIDropDownMenu` doesn't update its box**: set its text in `onItemSelected` (or fill `_UpdateItem`).
- **Config entries of an enum type of our own** can't be bound again after a hot reload (the previous version's enum is
  another type: `InvalidCastException`). `Settings.Bind` replaces such an entry and keeps its value.
- Screenshots taken right after a change can show the frame before it, the game runs at ~1 fps while unfocused: wait a
  second or two before `sod shot`.

## Step 12 — reset to default; one column on narrow screens (works)
- **The reset arrow**: the game has one, `BtnDWDragonsOptionsResetUp` / `...ResetHighlight` (33x33) in the Options and Common
  sprite sheets, though no window in the hub shows it. Found by listing every loaded `UIAtlas`'s sprites by name; to see one,
  `Graphics.Blit` the atlas texture into a `RenderTexture`, `ReadPixels`, `EncodeToPNG` (on Direct3D the read-back is top
  down: crop with the sprite's own x/y). The Settings window's sprite using that sheet (`PfUiDragonsOptionsAtlas--Ref`) isn't
  under `Anchor-Center`. The arrow is a new `UISprite` + `BoxCollider` + `UIEventListener` (not a KAWidget, so NGUI's own
  click and hover reach it), counted with `Lists.Count`; hidden with `SetActive`, not `enabled`, since `Focus` re-enables the
  widgets it disabled.
- **`ConfigFile.SettingChanged`'s sender is the entry**, not the file. A handler that unhooks itself (a hot reload's previous
  version, once its popup is gone) must use `e.ChangedSetting.ConfigFile`.
- **Slider steps** were 1% steps counted from 0, so a default like 0.25 on a 0.05..1 slider (0.0095 steps) was out of reach:
  steps now count from the slider's start, and within half a step of the default the value is the default.
- Comparing a float with its default after `Convert.ChangeType` and back to double differs in the 8th digit: compare with a
  tolerance.
- **Narrow screens**: the screen is 768 units high; a 664x699 window (two games side by side on the PC) is ~730 wide, so two
  columns left 240-unit rows with no room for a slider. Under 360 per row, one column.
- To fake a change from elsewhere: `entry.SetSerializedValue("...")` from `sod eval`; to fake typing in a value box:
  `box.value = "..."; EventDelegate.Execute(box.onSubmit)`. The game's idle "Notification" is a uGUI `UIGenericDB`; its OK
  button takes `ExecuteEvents.pointerClickHandler`, not `Click()`.

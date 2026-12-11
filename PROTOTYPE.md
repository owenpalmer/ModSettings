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
- **No automatic restart** (tried and dropped): "Restart now" quit the game and play.sh relaunched it, first on exit
  code 42, then on a `relaunch.request` marker file because the dev client crashes on every quit (Mono GC fault in
  Unity's teardown after exceptions in the game's `SanctuaryPet.OnDestroy` -> `GlowManager`; see `Player.log` in
  the prefix's `AppData/LocalLow/JumpStart/SoD/`) and the crash replaces the exit code. It worked, but the
  relaunch took ~30 s with no window, so players couldn't tell. Now Apply just says which mods change on restart.
- **Runtime hooks** (`OnModDisable`/`OnModEnable`, see README): tested with a throwaway plugin defined through
  DevBridge and registered by hand in `Chainloader.PluginInfos` (PluginInfo setters are internal: set them with
  `Traverse`; a plugin class compiled in memory gets no `Config`, so give it one). Live-off state is kept in a static
  set because the Mod objects are rebuilt every time the page opens.
- `play.sh` edits are safe while it runs (the editor replaces the file; bash keeps reading the old, deleted one),
  but they only apply from the next launch.

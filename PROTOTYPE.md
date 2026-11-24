# Mods tab — live prototype log

Built live in the running game through DevBridge (`sod eval`), verified on screen step by step.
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

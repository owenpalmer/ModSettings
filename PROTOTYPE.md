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

using System;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// Adds to every Settings window (UiOptions):
///   - a "Mods" tab whose page is a scrolling list of installed mods
///   - a modal (a copy of the Hotkeys popup) listing one mod's settings, opened by clicking a mod
/// The window is destroyed on close and re-created from its prefab on open, so everything is built
/// per window from UiOptions.Initialize.
/// </summary>
internal static class ModsTab
{
    private const string TabName = "TglTabMods";
    private const string PageName = "TabPageMods";
    private const string ModalName = "PfUiModSettingsPopUp";
    private const string ApplyName = "BtnModsApply", StatusName = "TxtModsStatus";
    private const float BarHeight = 80; // under the Mods list: status line + Apply
    internal static readonly ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("ModSettings");

    /// <summary>(Re)installs patches and rebuilds the UI in any open Settings window. Safe to call repeatedly (hot reload).</summary>
    public static string Install()
    {
        var harmony = new Harmony(Plugin.Guid);
        harmony.UnpatchSelf();

        int windows = 0;
        foreach (UiOptions ui in Object.FindObjectsOfType<UiOptions>())
        {
            bool wasShowing = Teardown(ui);
            Build(ui);
            if (wasShowing)
                ShowPage(ui); // keep the page on screen across a hot reload
            windows++;
        }

        harmony.Patch(AccessTools.Method(typeof(UiOptions), "Initialize"), postfix: Hook(nameof(InitPostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiOptions), nameof(UiOptions.OnClick)), postfix: Hook(nameof(OnClickPostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiOptions), "ToggleSettingsTab"), postfix: Hook(nameof(TogglePostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiHotkeys), nameof(UiHotkeys.SetVisibility)), postfix: Hook(nameof(ModalVisibilityPostfix)));
        harmony.Patch(AccessTools.Method(typeof(KAUIMenu), nameof(KAUIMenu.OnClick), new[] { typeof(KAWidget) }),
                      postfix: new HarmonyMethod(typeof(Rows), nameof(Rows.OnMenuClickPostfix)));
        harmony.Patch(AccessTools.Method(typeof(KAInput), nameof(KAInput.GetAxis), new[] { typeof(string) }), prefix: Hook(nameof(CameraZoomPrefix)));
        InputGuard.Install(harmony);
        return $"Mod Settings installed (rebuilt in {windows} open Settings window(s))";
    }

    private static HarmonyMethod Hook(string name) => new(typeof(ModsTab), name);

    private static void InitPostfix(UiOptions __instance) => Guard(() => Build(__instance));

    // Postfix, not prefix: the game's handler calls base.OnClick, which is what makes the toggle check itself.
    private static void OnClickPostfix(UiOptions __instance, KAWidget inWidget)
    {
        if (inWidget != null && inWidget.name == TabName)
            Guard(() => ShowPage(__instance));
        else if (inWidget != null && inWidget.name == ApplyName)
            Guard(Rows.OnApplyClicked);
    }

    private static void TogglePostfix(UiOptions __instance)
    {
        Transform page = __instance.transform.Find("Anchor-Center/" + PageName);
        if (page != null)
            page.gameObject.SetActive(false);
    }

    // Our modal reuses UiHotkeys (its close button calls SetVisibility(false)). KAUI visibility doesn't
    // reach our list (a separate KAUI), so deactivate the whole modal when it's hidden.
    private static void ModalVisibilityPostfix(UiHotkeys __instance, bool inVisible)
    {
        if (__instance.name == ModalName && !inVisible)
            __instance.gameObject.SetActive(false);
    }

    // ------------------------------------------------------------------ building

    private static void Build(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        Transform tabs = center.Find("Tabs");
        if (tabs.Find(TabName) != null)
            return;

        // Tab: a copy of "Account", one 81 px slot below it.
        GameObject src = tabs.Find("TglTabAccount").gameObject;
        GameObject tab = Object.Instantiate(src, tabs);
        tab.name = TabName;
        tab.transform.localPosition = new Vector3(-282, -52, src.transform.localPosition.z);
        tab.GetComponent<KAWidget>().SetText("Mods");
        // Each tab caches its radio-group siblings on first use; reset so they all include ours.
        foreach (KAToggleButton t in tabs.GetComponentsInChildren<KAToggleButton>(true))
            Traverse.Create(t).Field("mToggleButtons").SetValue(null);

        // Page: the list of mods in the Gameplay page menu's spot, with a bar under it for the status and Apply.
        Transform gameplay = center.Find("TabPageGameplay");
        var page = new GameObject(PageName) { layer = gameplay.gameObject.layer };
        page.transform.SetParent(center, false);
        page.SetActive(false);
        Vector3 area = gameplay.Find("UiSettingMenu").localPosition;
        var size = new Vector2(600, 434);
        Lists.Create(center, page.transform, "UiModsMenu", area + new Vector3(0, BarHeight / 2, 0), size - new Vector2(0, BarHeight), 51);
        BuildApplyBar(center, page.transform, new Vector2(area.x - size.x / 2, area.x + size.x / 2), area.y - size.y / 2 + BarHeight / 2);

        BuildModal(ui, center);
    }

    /// <summary>[status line ........ (Apply)] under the Mods list; Apply is a copy of the Audio/Visual page's (the
    /// Graphics settings') button. Its KAWidget finds its KAUI on Start, so clicks arrive at UiOptions.OnClick.</summary>
    private static void BuildApplyBar(Transform center, Transform page, Vector2 xRange, float y)
    {
        float statusRight = xRange.y;
        Transform template = center.Find("TabPageAudioVisual/PfUiGraphicSettings/BtnApply");
        if (template != null)
        {
            GameObject apply = Lists.InstantiateInactive(template.gameObject, page);
            apply.name = ApplyName;
            // The original may be wearing its disabled tint. Enabling restores UIWidget.pOrgColorTint, which isn't
            // serialized, so the copy would keep the grey as its "real" colour; carry the real colours over.
            UIWidget[] from = template.GetComponentsInChildren<UIWidget>(true), to = apply.GetComponentsInChildren<UIWidget>(true);
            for (int i = 0; i < from.Length && i < to.Length; i++)
            {
                Color c = from[i].pOrgColorTint.a > 0 ? from[i].pOrgColorTint : from[i].color;
                to[i].color = c;
                to[i].pOrgColorTint = c;
            }
            float halfWidth = apply.GetComponent<BoxCollider>().size.x / 2;
            apply.transform.localPosition = new Vector3(xRange.y - 14 - halfWidth, y, 0);
            apply.SetActive(true);
            statusRight = xRange.y - 14 - 2 * halfWidth - 16;
        }
        else
            Log.LogWarning("Apply button template not found; mod switches can't be saved.");

        GameObject status = Object.Instantiate(center.Find("TabPageGameplay/BtnSettingsTemplate/Label").gameObject, page);
        status.name = StatusName;
        status.SetActive(true);
        UILabel label = status.GetComponent<UILabel>();
        label.enabled = true; // template widgets are hidden by disabling them
        label.pivot = UIWidget.Pivot.Left;
        label.alignment = NGUIText.Alignment.Left;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.fontSize = 22;
        label.width = (int)(statusRight - xRange.x - 20);
        label.height = 60;
        label.depth = 10;
        label.text = "";
        status.transform.localPosition = new Vector3(xRange.x + 20, y, 0);
    }

    /// <summary>A copy of the Hotkeys popup with the keyboard picture removed and a scrolling list instead.</summary>
    private static void BuildModal(UiOptions ui, Transform center)
    {
        Transform hotkeys = ui.transform.Find("PfUiHotKeysPopUp");
        GameObject modal = Lists.InstantiateInactive(hotkeys.gameObject, ui.transform);
        modal.name = ModalName;
        Transform content = modal.transform.Find("Anchor-Center");
        foreach (Transform child in content.Cast<Transform>().Where(c => c.name.StartsWith("Grp")).ToArray())
            Object.DestroyImmediate(child.gameObject); // keyboard rows, numpad, arrows, legend

        int depth = modal.GetComponent<UIPanel>().depth + 1;
        Lists.Create(center, content, "UiModSettingsMenu", new Vector3(0, -22, 0), new Vector2(820, 430), depth);
        // the modal stays inactive until a mod is clicked
    }

    // ------------------------------------------------------------------ showing

    private static void ShowPage(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        Transform page = center.Find(PageName);
        if (page == null)
            return;
        ui.TabPageAudioVisual.SetActive(false);
        ui.TabPageGameplay.SetActive(false);
        ui.TabPageAccount.SetActive(false);
        page.gameObject.SetActive(true);
        center.Find("Tabs/" + TabName)?.GetComponent<KAToggleButton>()?.SetChecked(true);
        Rows.PopulateMods(page.GetComponentInChildren<UiSettingsMenu>(true), center.Find("TabPageGameplay"),
                          page.Find(ApplyName)?.GetComponent<KAWidget>(), page.Find(StatusName)?.GetComponent<UILabel>());
    }

    internal static void OpenModal(UiOptions ui, PluginInfo plugin)
    {
        Transform modal = ui.transform.Find(ModalName);
        if (modal == null)
            return;
        modal.gameObject.SetActive(true);
        var popup = modal.GetComponent<UiHotkeys>();
        popup.SetVisibility(true);
        KAUI.SetExclusive(popup);
        modal.Find("Anchor-Center/TxtHeading")?.GetComponent<KAWidget>()?.SetText(plugin.Metadata.Name);
        Rows.PopulateSettings(modal.GetComponentInChildren<UiSettingsMenu>(true), ui.transform.Find("Anchor-Center"), plugin);
    }

    // While our page or modal is up, the mouse wheel scrolls the list instead of zooming the camera.
    private static bool CameraZoomPrefix(string inAxisName, ref float __result)
    {
        if (inAxisName != "CameraZoom" || !Rows.AnyListVisible())
            return true;
        __result = 0f;
        return false;
    }

    /// <summary>Removes a previous version's UI; returns whether the Mods page was on screen.</summary>
    private static bool Teardown(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        Transform page = center.Find(PageName);
        bool showing = page != null && page.gameObject.activeSelf;
        foreach (Transform t in new[] { center.Find("Tabs/" + TabName), page, ui.transform.Find(ModalName) })
        {
            if (t == null)
                continue;
            // Detach first: Destroy is deferred, and siblings shouldn't find it in the meantime.
            t.SetParent(null, false);
            t.gameObject.SetActive(false);
            Object.Destroy(t.gameObject);
        }
        return showing;
    }

    internal static void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Log.LogError(e); }
    }
}

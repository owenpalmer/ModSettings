using System;
using System.Linq;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// Adds the "Mods" tab + page to every Settings window (UiOptions). The window is destroyed on close
/// and re-created from its prefab on open, so the tab is built per window from UiOptions.Initialize.
/// </summary>
internal static class ModsTab
{
    private const string TabName = "TglTabMods";
    private const string PageName = "TabPageMods";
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
                Show(ui); // keep the page on screen across a hot reload
            windows++;
        }

        harmony.Patch(AccessTools.Method(typeof(UiOptions), "Initialize"), postfix: Hook(nameof(InitPostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiOptions), nameof(UiOptions.OnClick)), postfix: Hook(nameof(OnClickPostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiOptions), "ToggleSettingsTab"), postfix: Hook(nameof(TogglePostfix)));
        harmony.Patch(AccessTools.Method(typeof(KAUIMenu), nameof(KAUIMenu.OnClick), new[] { typeof(KAWidget) }),
                      postfix: new HarmonyMethod(typeof(Rows), nameof(Rows.OnMenuClickPostfix)));
        return $"Mod Settings installed (rebuilt in {windows} open Settings window(s))";
    }

    private static HarmonyMethod Hook(string name) => new(typeof(ModsTab), name);

    private static void InitPostfix(UiOptions __instance) => Guard(() => Build(__instance));

    // Postfix, not prefix: the game's handler calls base.OnClick, which is what makes the toggle check itself.
    private static void OnClickPostfix(UiOptions __instance, KAWidget inWidget)
    {
        if (inWidget != null && inWidget.name == TabName)
            Guard(() => Show(__instance));
    }

    private static void TogglePostfix(UiOptions __instance)
    {
        Transform page = __instance.transform.Find("Anchor-Center/" + PageName);
        if (page != null)
            page.gameObject.SetActive(false);
    }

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

        // Page: an emptied copy of the Gameplay page's scrolling menu, one column of 600 px cells.
        Transform gameplay = center.Find("TabPageGameplay");
        var page = new GameObject(PageName) { layer = gameplay.gameObject.layer };
        page.transform.SetParent(center, false);
        page.SetActive(false);
        GameObject menuRoot = Object.Instantiate(gameplay.Find("UiSettingMenu").gameObject, page.transform);
        menuRoot.name = "UiModsMenu";
        menuRoot.GetComponentInChildren<UiSettingsMenu>(true)._SettingOptions = new UiSettingsMenu.SettingOption[0];
        KAUIMenuGrid grid = menuRoot.GetComponentInChildren<KAUIMenuGrid>(true);
        // The clone hasn't started, so it has no registered items; remove the copied buttons directly.
        foreach (Transform c in grid.transform.Cast<Transform>().ToList())
            Object.Destroy(c.gameObject);
        grid.maxPerLine = 1;
        grid.cellWidth = 600;
        Vector3 gp = grid.transform.localPosition;
        grid.transform.localPosition = new Vector3(0, gp.y, gp.z);
    }

    private static void Show(UiOptions ui)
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
        Rows.Populate(page.GetComponentInChildren<UiSettingsMenu>(true), center.Find("TabPageGameplay"));
    }

    /// <summary>Removes a previous version's tab/page; returns whether the page was on screen.</summary>
    private static bool Teardown(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        Transform page = center.Find(PageName);
        bool showing = page != null && page.gameObject.activeSelf;
        foreach (Transform t in new[] { center.Find("Tabs/" + TabName), page })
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

using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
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
    // Our own names: UIExpansionLibrary (another mod that adds a "Mods" tab) calls its tab TglTabMods and its page
    // TabPageMods, finds things by those names, and doesn't check whether they're taken.
    private const string TabName = "TglTabModSettings";
    private const string PageName = "TabPageModSettings";
    private const string ModalName = "PfUiModSettingsPopUp";
    private const string StatusName = "TxtModsStatus", RestartName = "BtnModsRestart";
    private const float TabX = -282, TabTop = 191, TabPitch = 81, TabRoom = 375; // the tab column, down to "Viking List"
    // The Mods list fills the window's inner frame, less the status line ("Restart required: ...") while there is one.
    internal const float ListHeight = 438, StatusHeight = 54;
    internal static readonly ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("ModSettings");

    /// <summary>(Re)installs patches and rebuilds the UI in any open Settings window. Safe to call repeatedly (hot reload).</summary>
    public static string Install(ConfigFile config)
    {
        Settings.Bind(config);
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

        harmony.Patch(AccessTools.Method(typeof(UiOptions), "Initialize"), 
                      postfix: new HarmonyMethod(typeof(ModsTab), nameof(InitPostfix)) { priority = Priority.Last }); // after other mods added their tabs
        harmony.Patch(AccessTools.Method(typeof(UiOptions), nameof(UiOptions.OnClick)), postfix: Hook(nameof(OnClickPostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiOptions), "ToggleSettingsTab"), postfix: Hook(nameof(TogglePostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiHotkeys), nameof(UiHotkeys.SetVisibility)), postfix: Hook(nameof(ModalVisibilityPostfix)));
        harmony.Patch(AccessTools.Method(typeof(UiHotkeys), nameof(UiHotkeys.OnClick)), postfix: Hook(nameof(ModalClickPostfix)));
        harmony.Patch(AccessTools.Method(typeof(KAUIMenu), nameof(KAUIMenu.OnClick), new[] { typeof(KAWidget) }),
                      postfix: new HarmonyMethod(typeof(Rows), nameof(Rows.OnMenuClickPostfix)));
        harmony.Patch(AccessTools.Method(typeof(KAUIMenu), "ButtonClicked"), prefix: new HarmonyMethod(typeof(Rows), nameof(Rows.ArrowStepPrefix)));
        harmony.Patch(AccessTools.Method(typeof(KAUIDropDownMenu), nameof(KAUIDropDownMenu.UpdateState)),
                      postfix: new HarmonyMethod(typeof(Rows), nameof(Rows.DropdownPostfix)));
        harmony.Patch(AccessTools.Method(typeof(KAInput), nameof(KAInput.GetAxis), new[] { typeof(string) }), prefix: Hook(nameof(CameraZoomPrefix)));
        InputGuard.Install(harmony);
        return $"Mod Settings installed (rebuilt in {windows} open Settings window(s))";
    }

    private static HarmonyMethod Hook(string name) => new(typeof(ModsTab), name);

    private static void InitPostfix(UiOptions __instance) => Guard(() =>
    {
        CloseModal(__instance); // FastWindows shows the same window again, which may have been closed under an open popup
        Build(__instance);
    });

    // Postfix, not prefix: the game's handler calls base.OnClick, which is what makes the toggle check itself.
    private static void OnClickPostfix(UiOptions __instance, KAWidget inWidget)
    {
        if (inWidget == null)
            return;
        if (inWidget.name == TabName)
            Guard(() => ShowPage(__instance));
        else if (inWidget.name == RestartName)
            Guard(Restarter.Restart);
        else if (inWidget.transform.parent != null && inWidget.transform.parent.name == "Tabs")
            HidePage(__instance); // another mod's tab: the game's own ones also come through TogglePostfix
    }

    private static void TogglePostfix(UiOptions __instance) => HidePage(__instance);

    private static void HidePage(UiOptions ui)
    {
        Transform page = ui.transform.Find("Anchor-Center/" + PageName);
        if (page != null)
            page.gameObject.SetActive(false);
    }

    // Our modal reuses UiHotkeys (its close button calls SetVisibility(false)). KAUI visibility doesn't
    // reach our list (a separate KAUI), so deactivate the whole modal when it's hidden.
    private static void ModalVisibilityPostfix(UiHotkeys __instance, bool inVisible)
    {
        if (__instance.name != ModalName || inVisible)
            return;
        __instance.gameObject.SetActive(false);
        if (__instance.GetComponentInParent<UiOptions>(true) is not { } ui)
            return;
        SeeThrough.Hide(ui, __instance.transform, false);
        Guard(() => PopulatePage(ui, onlyIfOutdated: true)); // the popup may have been our own
    }

    // UiHotkeys only cares about its X, so the scrollbar's arrows wouldn't hear of their clicks.
    private static void ModalClickPostfix(UiHotkeys __instance, KAWidget inWidget)
    {
        if (__instance.name == ModalName && inWidget is KAScrollButton)
            inWidget.OnClick();
    }

    // ------------------------------------------------------------------ building

    private static void Build(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        Transform tabs = center.Find("Tabs");
        Transform tab = tabs.Find(TabName);
        if (tab == null)
        {
            Transform src = tabs.Find("TglTabAccount");
            tab = Object.Instantiate(src.gameObject, tabs).transform;
            tab.name = TabName;
            tab.localPosition = new Vector3(TabX, 0, src.localPosition.z);
        }

        // Ours goes under the last tab, which may be another mod's. The column has room for four; more are flattened a
        // little to fit.
        Transform[] column = tabs.Cast<Transform>().Where(t => t.gameObject.activeSelf)
                                 .OrderBy(t => t == tab).ThenByDescending(t => t.localPosition.y).ToArray();
        float pitch = Mathf.Min(TabPitch, TabRoom / column.Length);
        for (int i = 0; i < column.Length; i++)
        {
            column[i].localPosition = new Vector3(column[i].localPosition.x, TabTop + (TabPitch - pitch) / 2 - i * pitch, column[i].localPosition.z);
            column[i].localScale = new Vector3(1, pitch / TabPitch, 1);
        }
        bool taken = column.Any(t => t != tab && t.GetComponentInChildren<UILabel>()?.text == "Mods");
        tab.GetComponent<KAWidget>().SetText(taken ? "Mod Settings" : "Mods");
        // Each tab caches its radio-group siblings on first use; reset so they all include ours.
        foreach (KAToggleButton t in tabs.GetComponentsInChildren<KAToggleButton>(true))
            Traverse.Create(t).Field("mToggleButtons").SetValue(null);
        // The page is built on the tab's first click (BuildPage), the settings popup on Configure: most opens never show
        // them, and building them costs ~25 ms of every open otherwise.
    }

    /// <summary>The Mods page (cards + status line), unless this window has it already.</summary>
    private static void BuildPage(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        if (center.Find(PageName) != null)
            return;
        // Page: the mod cards in the Gameplay page menu's spot, with a status line at the bottom when it's needed.
        Transform gameplay = center.Find("TabPageGameplay");
        var page = new GameObject(PageName) { layer = gameplay.gameObject.layer };
        page.transform.SetParent(center, false);
        page.SetActive(false);
        Vector3 area = gameplay.Find("UiSettingMenu").localPosition - new Vector3(0, 2, 0); // the frame's middle
        var size = new Vector2(600, ListHeight);
        Lists.Create(center, page.transform, "UiModsMenu", area, size, 51);
        BuildStatusBar(center, page.transform, new Vector2(area.x - size.x / 2, area.x + size.x / 2), area.y - size.y / 2 + StatusHeight / 2);
        Lists.Count(page);
    }

    /// <summary>[which changes wait for a restart ........ (Restart)] at the bottom of the page. The button is a copy of the
    /// Graphics settings' "Default"; its KAWidget finds its KAUI on Start, so clicks arrive at UiOptions.OnClick.</summary>
    private static void BuildStatusBar(Transform center, Transform page, Vector2 xRange, float y)
    {
        Transform template = center.Find("TabPageAudioVisual/PfUiGraphicSettings/BtnDefault");
        if (template != null)
        {
            float halfWidth = template.GetComponent<BoxCollider>().size.x / 2 * ModCards.ButtonScale;
            xRange.y -= 20 + halfWidth;
            Lists.CopyButton(template, page, RestartName, "Restart", new Vector3(xRange.y, y, 0), ModCards.ButtonScale);
            xRange.y -= halfWidth;
        }

        GameObject status = Object.Instantiate(center.Find("TabPageGameplay/BtnSettingsTemplate/Label").gameObject, page);
        status.name = StatusName;
        status.SetActive(true);
        UILabel label = status.GetComponent<UILabel>();
        label.enabled = true; // template widgets are hidden by disabling them
        label.pivot = UIWidget.Pivot.Left;
        label.alignment = NGUIText.Alignment.Left;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.fontSize = 22;
        label.width = (int)(xRange.y - xRange.x - 36);
        label.height = 40;
        label.depth = 10;
        label.text = "";
        status.transform.localPosition = new Vector3(xRange.x + 20, y, 0);
    }

    /// <summary>A mod's settings popup: a copy of the Hotkeys popup, enlarged to nearly the whole screen, with a two-column
    /// scrolling list instead of the keyboard picture. Inactive.</summary>
    private static UiHotkeys BuildModal(UiOptions ui, string mod)
    {
        GameObject modal = Lists.InstantiateInactive(ui.transform.Find("PfUiHotKeysPopUp").gameObject, ui.transform);
        modal.name = ModalName;
        Transform content = modal.transform.Find("Anchor-Center");
        foreach (Transform child in content.Cast<Transform>().Where(c => c.name.StartsWith("Grp")).ToArray())
            Object.DestroyImmediate(child.gameObject); // keyboard rows, numpad, arrows, legend

        // The screen is 768 units high, and as wide as its shape makes it (1024 for 4:3, 1365 for 16:9).
        Camera camera = NGUITools.FindCameraForLayer(ui.gameObject.layer);
        float screen = ui.transform.InverseTransformPoint(camera.ViewportToWorldPoint(Vector3.one)).x
                       - ui.transform.InverseTransformPoint(camera.ViewportToWorldPoint(Vector3.zero)).x;
        var original = new Vector2(960, 580);
        Vector2 size = new(Mathf.Min(1150, screen - 70), 704), more = size - original;
        foreach (UIWidget part in content.Find("DBBacking").GetComponentsInChildren<UIWidget>(true)) // three frames in each other
        {
            part.width += (int)more.x;
            part.height += (int)more.y;
        }
        Transform close = content.Find("BtnClose"), title = content.Find("TxtHeading");
        close.localPosition += (Vector3)more / 2;
        title.localPosition += new Vector3(0, more.y / 2);

        var popup = modal.GetComponent<UiHotkeys>();
        SeeThrough.AddEye(ui, popup, new Vector3(-close.localPosition.x, close.localPosition.y), mod);
        // the innermost frame: 48 narrower than the popup, 80 lower, 7 below its middle
        Lists.Create(ui.transform.Find("Anchor-Center"), content, "UiModSettingsMenu", new Vector3(0, -7, 0), size - new Vector2(48 + 56, 80 + 36),
                     modal.GetComponent<UIPanel>().depth + 1, columns: 2);
        Lists.Count(modal);
        return popup;
    }

    // ------------------------------------------------------------------ showing

    private static void ShowPage(UiOptions ui)
    {
        BuildPage(ui);
        Transform center = ui.transform.Find("Anchor-Center");
        Transform page = center.Find(PageName);
        if (page == null)
            return;
        // The tab first: unchecking the others can make another mod show its page (UIExpansionLibrary does on any change).
        center.Find("Tabs/" + TabName)?.GetComponent<KAToggleButton>()?.SetChecked(true);
        foreach (Transform other in center)
            if (other.name.StartsWith("TabPage")) // the game's three and any other mod's
                other.gameObject.SetActive(other == page);
        PopulatePage(ui);
    }

    /// <summary>Fills the Mods page, if it's on screen.</summary>
    private static void PopulatePage(UiOptions ui, bool onlyIfOutdated = false)
    {
        Transform center = ui.transform.Find("Anchor-Center"), page = center.Find(PageName);
        if (page == null || !page.gameObject.activeInHierarchy || (onlyIfOutdated && !ModCards.Outdated))
            return;
        ModCards.Populate(page.GetComponentInChildren<UiSettingsMenu>(true), center, page.Find(StatusName)?.GetComponent<UILabel>(),
                          page.Find(RestartName)?.gameObject);
    }

    internal static void OpenModal(UiOptions ui, PluginInfo plugin)
    {
        if (ui.transform.Find(ModalName) is { } previous)
            Lists.Remove(previous.gameObject);
        UiHotkeys popup = BuildModal(ui, plugin.Metadata.GUID);
        popup.gameObject.SetActive(true);
        popup.SetVisibility(true);
        popup.transform.Find("Anchor-Center/TxtHeading")?.GetComponent<KAWidget>()?.SetText(plugin.Metadata.Name);
        Rows.PopulateSettings(popup.GetComponentInChildren<UiSettingsMenu>(true), ui.transform.Find("Anchor-Center"), plugin);
        SeeThrough.Apply(ui, popup, plugin.Metadata.GUID); // last: the rows are copies of the Settings window's widgets
    }

    /// <summary>Hides the settings popup, if it's open, and shows what it hid.</summary>
    private static void CloseModal(UiOptions ui)
    {
        Transform modal = ui.transform.Find(ModalName);
        if (modal != null && modal.gameObject.activeSelf)
            modal.GetComponent<UiHotkeys>().SetVisibility(false); // ModalVisibilityPostfix does the rest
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
        SeeThrough.Hide(ui, null, false);
        foreach (Transform t in new[] { center.Find("Tabs/" + TabName), page, ui.transform.Find(ModalName) })
            if (t != null)
                Lists.Remove(t.gameObject);
        return showing;
    }

    internal static void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Log.LogError(e); }
    }
}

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
    // The Mods list fills the window's inner frame under the order and filter dropdowns, less the status line ("Restart
    // required: ...") while there is one.
    internal const string HeaderName = "ModsSortFilter";
    private const float FrameWidth = 600, FrameHeight = 438, HeaderHeight = 58;
    internal const float ListHeight = FrameHeight - HeaderHeight, StatusHeight = 54;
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
        // Inactive first: Focus.End re-applies the eye's look, which takes input focus again (SetExclusive) while the
        // popup is still up. Ending Focus after UiHotkeys gave up the focus left a hidden window exclusive, and every
        // other window deaf (Escape while a toggle showed alone did it).
        __instance.gameObject.SetActive(false);
        Rows.Unwatch();
        Focus.End();
        KAUI.RemoveExclusive(__instance); // whatever ran in between, a hidden popup must not keep input focus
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
        Vector3 frame = Frame(center);
        var area = new Vector3(frame.x, frame.y - HeaderHeight / 2, frame.z);
        var size = new Vector2(FrameWidth, ListHeight);
        Lists.Create(center, page.transform, "UiModsMenu", area, size, 51);
        BuildStatusBar(center, page.transform, new Vector2(area.x - size.x / 2, area.x + size.x / 2), area.y - size.y / 2 + StatusHeight / 2);
        Lists.Count(page);
    }

    /// <summary>The middle of the window's inner frame, where the Gameplay page's list is.</summary>
    private static Vector3 Frame(Transform center) => center.Find("TabPageGameplay/UiSettingMenu").localPosition - new Vector3(0, 2, 0);

    /// <summary>[Sort [Alphabetical v]]  [Show [All v]] over the list: copies of the Graphics settings' dropdowns. A choice is
    /// saved and the list rebuilt. Built once the page shows: a dropdown that hasn't woken up puts its options in one place.</summary>
    private static void BuildHeader(UiOptions ui, Transform center, Transform page)
    {
        Transform dropdown = center.Find("TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate");
        Transform option = center.Find("TabPageAudioVisual/PfUiGraphicSettings/OptionTemplate");
        if (page.Find(HeaderName) != null || dropdown == null || option == null)
            return;
        var header = new GameObject(HeaderName) { layer = page.gameObject.layer };
        header.transform.SetParent(page, false);
        Vector3 frame = Frame(center);
        header.transform.localPosition = new Vector3(frame.x - FrameWidth / 2, frame.y + FrameHeight / 2 - HeaderHeight / 2, 0);
        const int depth = 60; // over the list (51) and its scrollbar
        float x = 24;
        void Add<T>(string label, ConfigEntry<T> entry, float boxWidth) where T : Enum
        {
            AddLabel(center, header.transform, label, x);
            x += 66;
            T[] values = (T[])Enum.GetValues(typeof(T));
            KAWidget box = null;
            box = Rows.AddDropdown(header.transform, dropdown, option, new Vector3(x + boxWidth / 2, 0, 0), boxWidth, depth,
                                   values.Select(Text).ToArray(), Array.IndexOf(values, entry.Value), label, i =>
                                   {
                                       entry.Value = values[i]; // BepInEx writes the file on every change
                                       box.SetText(Text(values[i]));
                                       PopulatePage(ui);
                                   }, ui);
            box.transform.parent.name = "Dropdown" + label;
            x += boxWidth + 30;
        }
        Add("Sort", Settings.Order, 254);
        Add("Show", Settings.Filter, 130);
    }

    /// <summary>What a choice says: the config file keeps the enum's names, which can't have spaces.</summary>
    private static string Text<T>(T value) => value is ModOrder.Recent ? "Recently Configured" : value.ToString();

    private static void AddLabel(Transform center, Transform parent, string text, float x)
    {
        GameObject copy = Object.Instantiate(center.Find("TabPageGameplay/BtnSettingsTemplate/Label").gameObject, parent);
        copy.name = "Label" + text;
        copy.SetActive(true);
        UILabel label = copy.GetComponent<UILabel>();
        label.enabled = true; // template widgets are hidden by disabling them
        label.textID = 0;
        label.text = text;
        label.ResetEnglishText();
        label.pivot = UIWidget.Pivot.Left;
        label.alignment = NGUIText.Alignment.Left;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.fontSize = 22;
        label.width = 62;
        label.height = 36;
        label.depth = 10;
        copy.transform.localPosition = new Vector3(x, 0, 0);
        Lists.Count(copy); // the page is awake by now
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

    private const float MinRowWidth = 360; // a setting row narrower than this squeezes its slider to nothing

    /// <summary>A mod's settings popup: a copy of the Hotkeys popup, enlarged to nearly the whole screen, with a scrolling list of
    /// two columns (one on a narrow screen) instead of the keyboard picture. Inactive.</summary>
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
        Vector2 list = size - new Vector2(48 + 56, 80 + 36);
        // Two columns where each still has room for a name, a slider and its box; on a narrow screen (a small window) one.
        int columns = Lists.RowWidth(list.x, 2) >= MinRowWidth ? 2 : 1;
        Lists.Create(ui.transform.Find("Anchor-Center"), content, "UiModSettingsMenu", new Vector3(0, -7, 0), list,
                     modal.GetComponent<UIPanel>().depth + 1, columns);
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
        BuildHeader(ui, center, page);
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
        Rows.Unwatch();
        Focus.End();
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

    /// <summary>A check that logs what it throws, and counts as false then.</summary>
    internal static bool Try(Func<bool> check)
    {
        try { return check(); }
        catch (Exception e) { Log.LogError(e); return false; }
    }
}

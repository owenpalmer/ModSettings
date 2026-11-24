public static class ModsUi
{
    const string TabName = "TglTabMods", PageName = "TabPageMods";

    // UiOptions.Initialize postfix: runs for every newly created Settings window.
    public static void InitPostfix(UiOptions __instance) { try { Build(__instance); } catch (System.Exception e) { Debug.LogError("[ModsUi] " + e); } }

    public static void Build(UiOptions ui)
    {
        Transform center = ui.transform.Find("Anchor-Center");
        Transform tabs = center.Find("Tabs");
        if (tabs.Find(TabName) != null) return;

        GameObject src = tabs.Find("TglTabAccount").gameObject;
        GameObject tab = UnityEngine.Object.Instantiate(src, tabs);
        tab.name = TabName;
        tab.transform.localPosition = new Vector3(-282, -52, src.transform.localPosition.z);
        tab.GetComponent<KAWidget>().SetText("Mods");
        foreach (var t in tabs.GetComponentsInChildren<KAToggleButton>(true)) Dev.Set(t, "mToggleButtons", null);

        Transform gameplay = center.Find("TabPageGameplay");
        var page = new GameObject(PageName);
        page.layer = gameplay.gameObject.layer;
        page.transform.SetParent(center, false);
        page.SetActive(false);
        GameObject menuRoot = UnityEngine.Object.Instantiate(gameplay.Find("UiSettingMenu").gameObject, page.transform);
        menuRoot.name = "UiModsMenu";
        var menu = menuRoot.GetComponentInChildren<UiSettingsMenu>(true);
        menu._SettingOptions = new UiSettingsMenu.SettingOption[0];
        var grid = menuRoot.GetComponentInChildren<KAUIMenuGrid>(true);
        foreach (Transform c in grid.transform.Cast<Transform>().ToList()) UnityEngine.Object.Destroy(c.gameObject);
        grid.maxPerLine = 1; grid.cellWidth = 600;
        var gp = grid.transform.localPosition; grid.transform.localPosition = new Vector3(0, gp.y, gp.z);
    }

    public static void OnClickPostfix(UiOptions __instance, KAWidget inWidget)
    {
        if (inWidget == null || inWidget.name != TabName) return;
        Transform page = __instance.transform.Find("Anchor-Center/" + PageName);
        if (page == null) return;
        __instance.TabPageAudioVisual.SetActive(false);
        __instance.TabPageGameplay.SetActive(false);
        __instance.TabPageAccount.SetActive(false);
        page.gameObject.SetActive(true);
        try { Populate(page.GetComponentInChildren<UiSettingsMenu>(true), __instance.transform.Find("Anchor-Center/TabPageGameplay")); }
        catch (System.Exception e) { Debug.LogError("[ModsUi] " + e); }
    }

    public static void TogglePostfix(UiOptions __instance)
    {
        Transform page = __instance.transform.Find("Anchor-Center/" + PageName);
        if (page != null) page.gameObject.SetActive(false);
    }

    public static void Populate(UiSettingsMenu m, Transform templates)
    {
        m.ClearItems(); ModsRows2.Rows.Clear(); ModsRows2.Menu = m;
        var info = BepInEx.Bootstrap.Chainloader.PluginInfos["com.aidanamite.FirstPerson"];
        var entry = info.Instance.Config[new BepInEx.Configuration.ConfigDefinition("Config", "Enabled")];
        var w = (KAToggleButton)m.DuplicateWidget(templates.Find("BtnMMO").GetComponent<KAWidget>(), UIAnchor.Side.Center);
        w.name = "ModRow_FirstPerson_Enabled";
        w.transform.Find("Background").GetComponent<UISprite>().width = 580;
        w.GetComponent<BoxCollider>().size = new Vector3(580, 66, 1);
        var label = w.transform.Find("Label").GetComponent<UILabel>(); label.width = 520; label.transform.localPosition = new Vector3(0, -2, 0);
        w.transform.Find("IcoMMO").gameObject.SetActive(false);
        var row = new ModRow { Entry = entry, Plugin = info.Metadata.Name };
        ModsRows2.Rows[w] = row;
        m.AddWidget(w); w.SetVisibility(true);
        w.SetChecked((bool)entry.BoxedValue);
        w.SetText(ModsRows2.Label(row));
    }
}

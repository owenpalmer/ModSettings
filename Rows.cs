using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// Fills the two lists: the Mods page (one row per installed mod) and the settings modal (one row per
/// setting of the clicked mod). Setting rows by type:
///   bool                       -> toggle (the game's MMO-style toggle button)
///   KeyCode / KeyboardShortcut -> click, then press a key (modifiers held count for shortcuts)
///   enum                       -> click to cycle values
///   int / float / double       -> click the left half to decrease, the right half to increase
/// Other types (strings, dictionaries, ...) are left to ConfigurationManager (F1).
/// </summary>
internal static class Rows
{
    private static readonly Color HeaderColor = new(0.839f, 0.616f, 0.267f); // the selected tab's gold
    private static readonly Color DisabledColor = new(0.6f, 0.6f, 0.6f);
    private static readonly Color WarningColor = new(1f, 0.55f, 0.2f);
    private const string CheckOn = "AniDWDragonsBaseTeammateSelectedSelected", CheckOff = "AniDWDragonsBaseTeammateSelectedIdle";

    private static KAUIMenu modsMenu, settingsMenu;
    private static readonly Dictionary<KAWidget, PluginInfo> modRows = new();
    private static readonly Dictionary<KAWidget, ConfigEntryBase> settingRows = new();
    private static List<Switches.Mod> mods = new();
    private static readonly Dictionary<Switches.Mod, KAWidget> modWidgets = new();
    private static KAWidget applyButton;
    private static UILabel statusLabel;
    private static Color normalColor = Color.white;
    private static int baseFontSize = 26;
    private const int MinRowFontSize = 20;
    private static KAWidget capturing;

    // Every key except "None" and mouse buttons (the click that starts capturing is a mouse button).
    private static readonly KeyCode[] CapturableKeys = ((KeyCode[])Enum.GetValues(typeof(KeyCode)))
        .Where(k => k != KeyCode.None && (k < KeyCode.Mouse0 || k > KeyCode.Mouse6)).Distinct().ToArray();
    private static readonly KeyCode[] Modifiers =
        { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt };

    public static bool IsCapturing => capturing != null;

    /// <summary>True while one of our value boxes has keyboard focus.</summary>
    public static bool IsTyping()
    {
        GameObject selected = UICamera.selectedObject;
        return UICamera.inputHasFocus && selected != null && settingsMenu != null && selected.transform.IsChildOf(settingsMenu.transform);
    }

    public static bool AnyListVisible() =>
        (modsMenu != null && modsMenu.gameObject.activeInHierarchy) ||
        (settingsMenu != null && settingsMenu.gameObject.activeInHierarchy);

    // ------------------------------------------------------------------ the Mods page

    /// <summary>One row per plugin (loaded, switched off, or not loaded), each with an on/off checkbox. Ticks are
    /// staged; the page's Apply button (<paramref name="apply"/>) saves them (switching mods with runtime hooks), and
    /// <paramref name="status"/> beside it says what's pending.</summary>
    public static void PopulateMods(UiSettingsMenu m, Transform templates, KAWidget apply, UILabel status)
    {
        m.ClearItems();
        modRows.Clear();
        modWidgets.Clear();
        modsMenu = m;
        applyButton = apply;
        statusLabel = status;
        KAWidget template = templates.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        UILabel templateLabel = template.transform.Find("Label").GetComponent<UILabel>();
        normalColor = templateLabel.color;
        baseFontSize = templateLabel.fontSize;
        // The name-visibility popup's checkbox (Selected = ticked, Idle = empty).
        Transform check = templates.Find("PfUINamesVisibilitySettings/BtnYourName/IcoCheckmark");

        mods = Switches.Scan();
        foreach (Switches.Mod mod in mods.Where(x => x.Guid != Plugin.Guid).OrderBy(x => x.Name))
        {
            KAWidget w = AddButton(m, template, $"ModRow_{mod.Guid}", mod.Name);
            modWidgets[mod] = w;
            if (mod.Loaded && EditableEntries(mod.Info).Any())
                modRows[w] = mod.Info;
            else
                Disable(w);
            if (check != null)
                AddSwitch(m, w, check, mod);
        }
        RefreshMods();
        SetArrowStep(m);
    }

    private static void AddSwitch(UiSettingsMenu m, KAWidget row, Transform template, Switches.Mod mod)
    {
        float half = Lists.RowWidth(m) / 2f;
        // Make room on the right for the checkbox.
        UILabel label = row.transform.Find("Label").GetComponent<UILabel>();
        label.width = (int)(half * 2 - 110);
        label.transform.localPosition = new Vector3(-25, label.transform.localPosition.y, 0);
        label.overflowMethod = UILabel.Overflow.ShrinkContent; // one line, smaller font when long
        label.maxLineCount = 1;

        GameObject box = Object.Instantiate(template.gameObject, row.transform);
        box.name = "Switch";
        box.SetActive(true);
        box.transform.localPosition = new Vector3(half - 40, 0, 0);
        box.transform.localScale = Vector3.one;
        UISprite sprite = box.GetComponent<UISprite>();
        sprite.enabled = true; // hidden in the template's closed popup
        UISprite bg = row.transform.Find("Background")?.GetComponent<UISprite>();
        sprite.depth = (bg != null ? bg.depth : 0) + 2;
        box.AddComponent<BoxCollider>().size = new Vector3(70, 60, 1);
        box.AddComponent<UIDragScrollView>().scrollView = m.GetComponent<KAUIDraggablePanel>();
        UIEventListener.Get(box).onClick += _ => ModsTab.Guard(() => OnSwitchClicked(mod));
    }

    /// <summary>Updates every mod row's text, colour and checkbox, the status line and the Apply button.</summary>
    private static void RefreshMods()
    {
        foreach (var pair in modWidgets)
        {
            Switches.Mod mod = pair.Key;
            KAWidget w = pair.Value;
            if (w == null)
                continue;
            int count = mod.Loaded ? EditableEntries(mod.Info).Count() : 0;
            List<Switches.Mod> offDeps = mod.WantOff ? new List<Switches.Mod>() : Switches.OffDependencies(mods, mod);
            string detail = offDeps.Count > 0 ? "needs " + Names(offDeps)
                : mod.Pending ? (mod.WantOff ? "off" : "on") + (mod.Unsaved && mod.SwitchesLive ? " once applied" : " after restart")
                : mod.RunningOff ? "off"
                : !mod.Loaded ? Switches.NotLoadedReason(mods, mod)
                : count == 0 ? "no settings" : count == 1 ? "1 setting" : $"{count} settings";
            w.SetText($"{mod.Name}   v{mod.Version}   ({detail})");
            SetLabelColor(w, offDeps.Count > 0 ? WarningColor : mod.Pending ? HeaderColor : count > 0 && !mod.RunningOff ? normalColor : DisabledColor);
            UISprite box = w.transform.Find("Switch")?.GetComponent<UISprite>();
            if (box != null)
                box.spriteName = mod.WantOff ? CheckOff : CheckOn;
        }
        // Labels shrink to fit one line; give every row the size the longest one needed, down to MinRowFontSize
        // (a longer label keeps shrinking on its own).
        List<UILabel> labels = modWidgets.Values.Where(w => w != null).Select(w => w.transform.Find("Label").GetComponent<UILabel>()).ToList();
        foreach (UILabel l in labels)
            l.fontSize = baseFontSize;
        int size = Math.Max(MinRowFontSize, labels.Select(l => { _ = l.printedSize; return l.finalFontSize; }).DefaultIfEmpty(baseFontSize).Min());
        foreach (UILabel l in labels)
            l.fontSize = size;

        int pending = modWidgets.Keys.Count(m => m.Pending), unsaved = modWidgets.Keys.Count(m => m.Unsaved);
        applyButton?.SetDisabled(pending == 0 && unsaved == 0);
        if (statusLabel == null)
            return;
        (statusLabel.text, statusLabel.color) =
            !Switches.PatcherInstalled ? ("Switches need ModSwitch in BepInEx/patchers", WarningColor)
            : unsaved > 0 ? ($"{Changes(unsaved)} not saved yet: press Apply", HeaderColor)
            : pending > 0 ? ($"Restart the game to apply {Changes(pending)}", HeaderColor)
            : ("Tick mods on or off, then press Apply", DisabledColor);
    }

    private static string Changes(int n) => n == 1 ? "1 change" : $"{n} changes";

    /// <summary>The page's Apply button: saves the ticks to the switch file (for the next launch), switches mods that
    /// have runtime hooks right away, and says which changes wait for a restart.</summary>
    internal static void OnApplyClicked()
    {
        if (modWidgets.Keys.Any(m => m.Unsaved))
            Switches.Save(mods);
        List<Switches.Mod> failed = Switches.SwitchLive(mods);
        RefreshMods();
        List<Switches.Mod> waiting = modWidgets.Keys.Where(m => m.Pending).OrderBy(m => m.Name).ToList();
        if (waiting.Count == 0)
            return; // everything switched live (or the changes were undone)
        string direction = waiting.All(m => m.WantOff) ? "off" : waiting.All(m => !m.WantOff) ? "on" : "on or off";
        string text = $"{Names(waiting)} will turn {direction} when you restart the game.";
        if (failed.Count > 0)
            text += $"\n{Names(failed)} couldn't switch while the game runs (see the BepInEx log).";
        if (!Switches.PatcherInstalled)
            text = "Saved, but the ModSwitch patcher isn't installed in BepInEx/patchers, so nothing changes until it is.";
        Dialog.Tell(text);
    }

    private static void OnSwitchClicked(Switches.Mod mod)
    {
        if (mod.WantOff)
        {
            List<Switches.Mod> deps = Switches.OffDependencies(mods, mod);
            if (deps.Count > 0)
            {
                Dialog.Ask($"{mod.Name} needs {Names(deps)}, which {(deps.Count == 1 ? "is" : "are")} off.\nTurn {(deps.Count == 1 ? "it" : "them")} on too?",
                           yes: () => Switch(deps.Concat(new[] { mod }), true), no: () => Switch(new[] { mod }, true));
                return;
            }
        }
        else
        {
            List<Switches.Mod> dependents = Switches.Dependents(mods, mod);
            if (dependents.Count > 0)
            {
                Dialog.Ask($"{Names(dependents)} need{(dependents.Count == 1 ? "s" : "")} {mod.Name} and won't load without it.\nTurn {mod.Name} off anyway?",
                           yes: () => Switch(new[] { mod }, false));
                return;
            }
        }
        Switch(new[] { mod }, mod.WantOff);
    }

    private static void Switch(IEnumerable<Switches.Mod> list, bool on)
    {
        foreach (Switches.Mod m in list)
            Switches.Stage(mods, m, on);
        if (modsMenu != null && modsMenu.gameObject.activeInHierarchy)
            RefreshMods();
    }

    private static string Names(IEnumerable<Switches.Mod> list) => string.Join(", ", list.Select(m => m.Name).ToArray());

    // ------------------------------------------------------------------ the settings modal

    public static void PopulateSettings(UiSettingsMenu m, Transform center, PluginInfo plugin)
    {
        Transform templates = center.Find("TabPageGameplay");
        Transform sliderTemplate = center.Find("TabPageAudioVisual/PfUiAudioSettings/MusicGroup/Slider");
        // The Graphics dropdowns' value field: an inset box we reuse for typed values.
        UISprite fieldStyle = center.Find("TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate/TxtSetting/Background")?.GetComponent<UISprite>();
        Transform dropdownTemplate = center.Find("TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate");
        Transform optionTemplate = center.Find("TabPageAudioVisual/PfUiGraphicSettings/OptionTemplate");
        m.ClearItems();
        settingRows.Clear();
        settingsMenu = m;
        capturing = null;
        KAWidget button = templates.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        KAWidget toggle = templates.Find("BtnMMO").GetComponent<KAWidget>();

        // Headers per config section; a mod with a single section (e.g. UnityExplorer) is split into
        // Settings and Keybinds instead.
        List<ConfigEntryBase> entries = EditableEntries(plugin).ToList();
        var groups = entries.Select(e => e.Definition.Section).Distinct().Count() > 1
            ? entries.GroupBy(e => e.Definition.Section).ToList()
            : entries.GroupBy(e => IsKey(e.SettingType) ? "Keybinds" : "Settings").OrderBy(g => g.Key == "Keybinds").ToList();
        foreach (var group in groups)
        {
            if (groups.Count > 1)
                AddHeader(m, button, group.Key);
            foreach (ConfigEntryBase entry in group)
            {
                string name = $"Setting_{entry.Definition.Section}_{entry.Definition.Key}";
                if (sliderTemplate != null && SliderRange(entry) is { } range)
                {
                    AddSliderRow(m, button, sliderTemplate, fieldStyle, name, entry, range);
                    continue;
                }
                if (entry.SettingType.IsEnum && !IsKey(entry.SettingType) && dropdownTemplate != null && optionTemplate != null) // KeyCode is an enum too
                {
                    AddDropdownRow(m, button, dropdownTemplate, optionTemplate, name, entry);
                    continue;
                }
                KAWidget w = AddButton(m, entry.SettingType == typeof(bool) ? toggle : button, name, Label(entry));
                settingRows[w] = entry;
                if (w is KAToggleButton t)
                    t.SetChecked((bool)entry.BoxedValue);
            }
        }
        SetArrowStep(m);
        m.GetComponent<UIScrollView>().ResetPosition();
    }

    /// <summary>The scrollbar arrows move the bar by a fixed fraction (_ScrollDelta, 10% by default);
    /// make one click scroll exactly one row.</summary>
    private static void SetArrowStep(KAUIMenu m)
    {
        float view = m.GetComponent<UIPanel>().baseClipRegion.w;
        float cell = m.GetComponentInChildren<KAUIMenuGrid>(true).cellHeight;
        float content = m.GetNumItems() * cell + 20;
        m._ScrollDelta = content > view ? Mathf.Clamp01(cell / (content - view)) : 1f;
    }

    private static IEnumerable<ConfigEntryBase> EditableEntries(PluginInfo info)
    {
        ConfigFile config = info.Instance?.Config;
        return config == null ? Enumerable.Empty<ConfigEntryBase>() : config.Keys.Select(k => config[k]).Where(IsEditable);
    }

    private static bool IsEditable(ConfigEntryBase e)
    {
        Type t = e.SettingType;
        bool supported = t == typeof(bool) || t == typeof(KeyCode) || t == typeof(KeyboardShortcut) || t.IsEnum ||
                         t == typeof(int) || t == typeof(float) || t == typeof(double);
        // ConfigurationManager convention: a tag object with Browsable = false hides the setting.
        bool hidden = e.Description.Tags.Any(tag => tag != null && Equals(Member(tag, "Browsable"), false));
        return supported && !hidden;
    }

    private static bool IsKey(Type t) => t == typeof(KeyCode) || t == typeof(KeyboardShortcut);

    private static object Member(object o, string name)
    {
        Type t = o.GetType();
        return t.GetField(name)?.GetValue(o) ?? t.GetProperty(name)?.GetValue(o, null);
    }

    // ------------------------------------------------------------------ row widgets

    private static KAWidget AddButton(UiSettingsMenu m, KAWidget template, string name, string text)
    {
        KAWidget w = m.DuplicateWidget(template, UIAnchor.Side.Center);
        w.name = name;
        Stretch(w, Lists.RowWidth(m));
        // The MMO template carries "Turn On"/"Turn Off" tooltips; ours shouldn't.
        w._TooltipInfo = new KATooltipInfo();
        if (w is KAToggleButton toggle)
            toggle._CheckedTooltipInfo = new KATooltipInfo();
        w.gameObject.AddComponent<UIDragScrollView>().scrollView = m.GetComponent<KAUIDraggablePanel>(); // drag + wheel scroll the list
        m.AddWidget(w);
        w.SetVisibility(true);
        w.SetText(text);
        return w;
    }

    /// <summary>Range a number setting's slider covers: its AcceptableValueRange, or for unbounded floats
    /// 0..~4x the default (rounded up to a nice number). Based on the default, not the current value, so the
    /// range is stable between visits; the value box takes anything beyond. Unbounded ints get no slider.</summary>
    private static (double min, double max, bool whole)? SliderRange(ConfigEntryBase e)
    {
        Type t = e.SettingType;
        if (t != typeof(float) && t != typeof(double) && t != typeof(int))
            return null;
        bool whole = t == typeof(int);
        AcceptableValueBase range = e.Description.AcceptableValues;
        object min = range != null ? Member(range, "MinValue") : null, max = range != null ? Member(range, "MaxValue") : null;
        if (min != null && max != null)
            return (Convert.ToDouble(min), Convert.ToDouble(max), whole);
        if (whole)
            return null;
        double top = NiceCeiling(Math.Max(1, Math.Abs(Convert.ToDouble(e.DefaultValue)) * 4));
        return (Convert.ToDouble(e.DefaultValue) < 0 ? -top : 0, top, false);
    }

    private static double NiceCeiling(double x)
    {
        double p = Math.Pow(10, Math.Floor(Math.Log10(x)));
        foreach (double m in new[] { 1, 2, 2.5, 5, 10 })
            if (m * p >= x)
                return m * p;
        return 10 * p;
    }

    /// <summary>[name][the game's Music slider][value box]. The box is a manual override: typed values only
    /// have to satisfy the setting's own AcceptableValueRange, so unbounded floats can go past the slider's end.</summary>
    private static void AddSliderRow(UiSettingsMenu m, KAWidget template, Transform sliderTemplate, UISprite fieldStyle, string name,
                                     ConfigEntryBase entry, (double min, double max, bool whole) range)
    {
        KAWidget row = AddButton(m, template, name, entry.Definition.Key);
        float half = Lists.RowWidth(m) / 2f;
        const float nameWidth = 230, gap = 16, boxWidth = 110;
        LabelLeft(row, half, nameWidth);

        // Children of the row widget, so they register with the row rather than as list items.
        Transform s = Object.Instantiate(sliderTemplate.gameObject, row.transform).transform;
        s.name = "Slider";
        s.localScale = new Vector3(0.8f, 0.8f, 1);
        float sliderLeft = -half + 24 + nameWidth + gap; // the track's pivot is its left end
        s.localPosition = new Vector3(sliderLeft, 0, 0);
        float sliderRight = sliderLeft + 400 * s.localScale.x;
        UISlider slider = s.GetComponent<UISlider>();
        UIInput box = AddValueBox(row.transform, new Vector3(sliderRight + gap + boxWidth / 2, 0, 0), boxWidth, range.whole, fieldStyle);

        double span = range.max - range.min;
        // The Music slider template comes with a fixed step count; floats slide continuously (snapped to 1% below).
        slider.numberOfSteps = range.whole && span <= 200 ? (int)span + 1 : 0;
        bool syncing = false; // setting one control from the other must not write back
        void Show()
        {
            syncing = true;
            slider.value = Mathf.Clamp01((float)((Convert.ToDouble(entry.BoxedValue) - range.min) / span));
            if (box != null)
                box.value = Format(entry.BoxedValue);
            syncing = false;
        }
        Show();

        EventDelegate.Add(slider.onChange, () =>
        {
            // NGUI also fires onChange on the slider's first frame (after our guard is off). Only write when
            // the slider has moved away from where the current value puts it; otherwise a typed value past
            // the slider's end (thumb pinned at max) would be clamped back on every visit.
            double current = Convert.ToDouble(entry.BoxedValue);
            if (syncing || Mathf.Abs(slider.value - Mathf.Clamp01((float)((current - range.min) / span))) < 0.0005f)
                return;
            double v = range.min + slider.value * span;
            v = range.whole ? Math.Round(v) : Math.Round(v / (span / 100)) * (span / 100); // 1% steps for floats
            entry.BoxedValue = Convert.ChangeType(Math.Round(v, 4), entry.SettingType);
            syncing = true;
            if (box != null)
                box.value = Format(entry.BoxedValue);
            syncing = false;
        });
        if (box == null)
            return;
        void Commit()
        {
            if (double.TryParse(box.value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double typed))
                entry.BoxedValue = Convert.ChangeType(range.whole ? Math.Round(typed) : typed, entry.SettingType); // BepInEx clamps to AcceptableValues
            Show();
        }
        EventDelegate.Add(box.onSubmit, Commit);
        UIEventListener.Get(box.gameObject).onSelect += (_, selected) => { if (!selected) Commit(); };
    }

    /// <summary>For rows holding their own control (slider, dropdown): no button look, as on the Audio/Visual
    /// page, and the label moved to the left. The row keeps its collider so dragging on it still scrolls.</summary>
    private static void LabelLeft(KAWidget row, float half, float width)
    {
        row.transform.Find("Background")?.gameObject.SetActive(false);
        UILabel label = row.transform.Find("Label").GetComponent<UILabel>();
        label.alignment = NGUIText.Alignment.Left;
        label.width = (int)width;
        label.transform.localPosition = new Vector3(-half + 24 + width / 2, label.transform.localPosition.y, 0);
    }

    /// <summary>[name ........ [value v]] using a copy of the Graphics settings' dropdown (UiGraphicSettingItem,
    /// whose Update closes the list on Cancel or a click elsewhere), widened for enum names.</summary>
    private static void AddDropdownRow(UiSettingsMenu m, KAWidget template, Transform dropdownTemplate, Transform optionTemplate,
                                       string name, ConfigEntryBase entry)
    {
        const float boxWidth = 260, boxHeight = 42;
        KAWidget row = AddButton(m, template, name, entry.Definition.Key);
        float half = Lists.RowWidth(m) / 2f;
        LabelLeft(row, half, half * 2 - boxWidth - 70);

        // A child of the row widget, so it registers with the row rather than as a list item.
        Transform item = Object.Instantiate(dropdownTemplate.gameObject, row.transform).transform;
        item.name = "Dropdown";
        item.localPosition = new Vector3(half - 24 - boxWidth / 2, 0, 0);
        var setting = item.GetComponent<UiGraphicSettingItem>();
        setting.Init(default, entry.Definition.Key); // wires the close-on-click-elsewhere behaviour
        setting.SetVisibility(true); // the template is a hidden widget, which disables everything under it

        item.Find("TxtOption")?.gameObject.SetActive(false); // the row label names the setting
        Transform valueBox = item.Find("TxtSetting");
        UISprite boxBg = valueBox.Find("Background").GetComponent<UISprite>();
        boxBg.width = (int)boxWidth;
        boxBg.height = (int)boxHeight;
        boxBg.depth = 2; // above the row's own background
        UILabel valueLabel = valueBox.Find("Label").GetComponent<UILabel>();
        valueLabel.pivot = UIWidget.Pivot.Left;
        valueLabel.width = (int)boxWidth - 52;
        valueLabel.alignment = NGUIText.Alignment.Left;
        valueLabel.transform.localPosition = new Vector3(-boxWidth / 2 + 14, 0, 0);
        valueLabel.depth = 3;

        // The arrow sits at the box's right end; its collider covers the whole box.
        Transform arrow = item.Find("BtnGraphicsDropDown");
        float arrowX = boxWidth / 2 - 22;
        arrow.localPosition = new Vector3(arrowX, 0, 0);
        arrow.Find("Background").GetComponent<UISprite>().depth = 4;
        BoxCollider arrowCol = arrow.GetComponent<BoxCollider>();
        arrowCol.enabled = true;
        arrowCol.center = new Vector3(-arrowX, 0, 0);
        arrowCol.size = new Vector3(boxWidth, boxHeight, 1);

        // The list: above our list and scrollbar, as wide as the box, using a widened option template.
        KAUIDropDownMenu dropdown = item.GetComponentInChildren<KAUIDropDownMenu>(true);
        int depth = m.GetComponent<UIPanel>().depth + 3;
        foreach (UIPanel panel in item.Find("Options").GetComponentsInChildren<UIPanel>(true))
            panel.depth = depth;
        UIPanel listPanel = dropdown.GetComponent<UIPanel>();
        Vector4 clip = listPanel.baseClipRegion;
        listPanel.baseClipRegion = new Vector4(0, clip.y, boxWidth, clip.w);
        dropdown.GetComponentInChildren<KAUIMenuGrid>(true).cellWidth = boxWidth;
        GameObject option = Lists.InstantiateInactive(optionTemplate.gameObject, item.Find("Options"));
        option.name = "WideOptionTemplate";
        option.GetComponentInChildren<UISprite>().width = (int)boxWidth - 6;
        UILabel optionLabel = option.GetComponentInChildren<UILabel>();
        optionLabel.width = (int)boxWidth - 26;
        optionLabel.transform.localPosition = new Vector3(-(boxWidth - 6) / 2 + 10, optionLabel.transform.localPosition.y, 0);
        option.GetComponent<BoxCollider>().size = new Vector3(boxWidth - 6, 30, 1);
        dropdown._Template = option.GetComponent<KAWidget>();

        var values = new Dictionary<KAWidget, object>();
        foreach (object v in Enum.GetValues(entry.SettingType))
        {
            KAWidget w = dropdown.AddWidget(v.ToString());
            w.SetText(v.ToString());
            values[w] = v;
        }
        valueBox.GetComponent<KAWidget>().SetText(entry.BoxedValue.ToString());
        // Start closed. The new list and options run Start on the next frame and show themselves (and
        // UpdateState(false) is a no-op while the list already counts as hidden), so close it afterwards.
        m.StartCoroutine(CloseAfterStart(dropdown));
        dropdown.onItemSelected += (w, _) =>
        {
            if (!values.TryGetValue(w, out object v))
                return;
            entry.BoxedValue = v;
            valueBox.GetComponent<KAWidget>().SetText(entry.BoxedValue.ToString());
        };
    }

    private static IEnumerator CloseAfterStart(KAUIDropDownMenu dropdown)
    {
        yield return null;
        yield return null;
        if (dropdown == null)
            yield break;
        dropdown.SetVisibility(true);
        dropdown.UpdateState(false);
    }

    private static char ValidateInteger(string text, int index, char ch) =>
        char.IsDigit(ch) || (ch == '-' && index == 0 && !text.Contains("-")) ? ch : (char)0;

    private static char ValidateFloat(string text, int index, char ch) =>
        ch == '.' && !text.Contains(".") ? ch : ValidateInteger(text, index, ch);

    /// <summary>A small number box made from the game's mobile chat KAEditBox (the one without chat handlers).</summary>
    private static UIInput AddValueBox(Transform row, Vector3 position, float width, bool whole, UISprite fieldStyle)
    {
        KAEditBox template = Resources.FindObjectsOfTypeAll<KAEditBox>()
            .Where(e => e.gameObject.scene.IsValid() && e.GetComponent<UIInput>() != null)
            .OrderBy(e => e.GetComponent<UIInput>().onSubmit.Count).FirstOrDefault();
        if (template == null)
            return null;
        KAEditBox edit = Object.Instantiate(template.gameObject, row).GetComponent<KAEditBox>();
        edit.name = "ValueBox";
        edit.transform.localPosition = position;
        edit._DefaultText = new LocaleString("");
        UIInput input = edit.GetComponent<UIInput>();
        input.onSubmit.Clear();
        input.onChange.Clear();
        input.characterLimit = 12;
        // KAEditBox installs its own onValidate (accepts anything); a custom validator makes NGUI skip its
        // built-in Integer/Float validation, so replace it with ours.
        input.onValidate = whole ? ValidateInteger : ValidateFloat;
        const int height = 44;
        UISprite bg = edit.GetComponentsInChildren<UISprite>(true).FirstOrDefault();
        if (bg != null)
        {
            bg.transform.parent.localPosition = Vector3.zero; // the chat background sits under an offset holder
            bg.transform.localPosition = Vector3.zero;
            bg.width = (int)width;
            bg.height = height;
            bg.depth = 2; // the chat background sits at -3, i.e. under the row's own background
            if (fieldStyle != null)
            {
                bg.atlas = fieldStyle.atlas;
                bg.spriteName = fieldStyle.spriteName;
                bg.type = fieldStyle.type;
                bg.color = fieldStyle.color;
            }
        }
        UILabel label = input.label;
        label.width = (int)width - 16;
        label.height = height - 8;
        label.alignment = NGUIText.Alignment.Center;
        label.pivot = UIWidget.Pivot.Center;
        label.transform.localPosition = Vector3.zero;
        label.depth = 4;
        BoxCollider col = edit.GetComponent<BoxCollider>();
        col.center = Vector3.zero; // the chat box's collider is offset for its own layout
        col.size = new Vector3(width, height, 1);
        return input;
    }

    private static void AddHeader(UiSettingsMenu m, KAWidget template, string text)
    {
        KAWidget w = AddButton(m, template, "Header_" + text, text);
        w.transform.Find("Background")?.gameObject.SetActive(false);
        BoxCollider col = w.GetComponent<BoxCollider>();
        if (col != null)
            col.enabled = false;
        SetLabelColor(w, HeaderColor);
    }

    private static void Disable(KAWidget w)
    {
        BoxCollider col = w.GetComponent<BoxCollider>();
        if (col != null)
            col.enabled = false;
        SetLabelColor(w, DisabledColor);
    }

    private static void SetLabelColor(KAWidget w, Color color)
    {
        UILabel label = w.transform.Find("Label")?.GetComponent<UILabel>();
        if (label != null)
            label.color = color;
    }

    /// <summary>Widens a 280 px settings button to <paramref name="width"/>; hides its icon.</summary>
    private static void Stretch(KAWidget w, int width)
    {
        UISprite bg = w.transform.Find("Background")?.GetComponent<UISprite>();
        if (bg != null)
            bg.width = width;
        BoxCollider col = w.GetComponent<BoxCollider>();
        if (col != null)
            col.size = new Vector3(width, col.size.y, col.size.z);
        UILabel label = w.transform.Find("Label")?.GetComponent<UILabel>();
        if (label != null)
        {
            label.width = width - 60;
            label.transform.localPosition = new Vector3(0, label.transform.localPosition.y, 0);
        }
        foreach (string icon in new[] { "IcoMMO", "Icon" })
            w.transform.Find(icon)?.gameObject.SetActive(false);
    }

    private static string Label(ConfigEntryBase e, string valueOverride = null)
    {
        string value = valueOverride ?? e.BoxedValue switch
        {
            bool b => b ? "ON" : "OFF",
            float or double or int => $"<  {Format(e.BoxedValue)}  >",
            null => "none",
            object v => v.ToString(),
        };
        return $"{e.Definition.Key}   {value}";
    }

    private static string Format(object number) => number is float or double
        ? Convert.ToDouble(number).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
        : number.ToString();

    // ------------------------------------------------------------------ clicks

    // KAUIMenu.OnClick postfix; ignores every menu but ours.
    internal static void OnMenuClickPostfix(KAUIMenu __instance, KAWidget inWidget)
    {
        if (inWidget == null)
            return;
        if (__instance == modsMenu && modRows.TryGetValue(inWidget, out PluginInfo plugin))
            ModsTab.Guard(() => ModsTab.OpenModal(inWidget.GetComponentInParent<UiOptions>(), plugin));
        else if (__instance == settingsMenu && settingRows.TryGetValue(inWidget, out ConfigEntryBase entry))
            ModsTab.Guard(() => OnSettingClicked(inWidget, entry));
    }

    private static void OnSettingClicked(KAWidget w, ConfigEntryBase entry)
    {
        object value = entry.BoxedValue;
        Type type = entry.SettingType;
        if (value is bool b)
        {
            entry.BoxedValue = !b;
            (w as KAToggleButton)?.SetChecked(!b);
        }
        else if (IsKey(type))
        {
            if (capturing == w)
                capturing = null; // clicking again cancels
            else
                settingsMenu.StartCoroutine(CaptureKey(w, entry));
            return;
        }
        else if (type.IsEnum)
        {
            Array values = Enum.GetValues(type);
            entry.BoxedValue = values.GetValue((Array.IndexOf(values, value) + 1) % values.Length);
        }
        else
        {
            Step(w, entry);
        }
        w.SetText(Label(entry));
    }

    /// <summary>Numbers: the click's side of the button decides the direction.</summary>
    private static void Step(KAWidget w, ConfigEntryBase entry)
    {
        Camera cam = UICamera.currentCamera != null ? UICamera.currentCamera : NGUITools.FindCameraForLayer(w.gameObject.layer);
        float localX = w.transform.InverseTransformPoint(cam.ScreenToWorldPoint(UICamera.lastEventPosition)).x;
        int direction = localX < 0 ? -1 : 1;

        Type type = entry.SettingType;
        double current = Convert.ToDouble(entry.BoxedValue);
        AcceptableValueBase range = entry.Description.AcceptableValues;
        object min = range != null ? Member(range, "MinValue") : null;
        object max = range != null ? Member(range, "MaxValue") : null;
        double step = min != null && max != null ? (Convert.ToDouble(max) - Convert.ToDouble(min)) / 20 : type == typeof(int) ? 1 : 0.1;
        if (type == typeof(int))
            step = Math.Max(1, Math.Round(step));

        double next = Math.Round(current + direction * step, 4);
        if (min != null)
            next = Math.Max(next, Convert.ToDouble(min));
        if (max != null)
            next = Math.Min(next, Convert.ToDouble(max));
        entry.BoxedValue = Convert.ChangeType(next, type);
    }

    private static IEnumerator CaptureKey(KAWidget w, ConfigEntryBase entry)
    {
        if (capturing != null && settingRows.TryGetValue(capturing, out ConfigEntryBase previous))
            capturing.SetText(Label(previous)); // only one row captures at a time
        capturing = w;
        w.SetText(Label(entry, "press a key...  (Esc cancels)"));
        yield return null; // skip the frame of the click itself

        KeyCode released = KeyCode.None; // the key we wait on before releasing the input guard
        while (capturing == w)
        {
            InputGuard.Bypass = true;
            bool cancel = Input.GetKeyDown(KeyCode.Escape);
            KeyCode pressed = cancel ? KeyCode.Escape : CapturableKeys.FirstOrDefault(Input.GetKeyDown);
            KeyCode[] held = pressed == KeyCode.None ? null : Modifiers.Where(k => k != pressed && Input.GetKey(k)).ToArray();
            InputGuard.Bypass = false;
            if (pressed != KeyCode.None)
            {
                if (!cancel)
                    entry.BoxedValue = entry.SettingType == typeof(KeyboardShortcut) ? new KeyboardShortcut(pressed, held) : pressed;
                released = pressed;
                break;
            }
            yield return null;
        }
        if (w != null)
            w.SetText(Label(entry));
        // Keep game actions and hotkeys blocked until the key comes back up, or its key-up (e.g. K for the
        // journal, now bound to K) would fire right after binding.
        while (capturing == w && released != KeyCode.None)
        {
            InputGuard.Bypass = true;
            bool down = Input.GetKey(released);
            InputGuard.Bypass = false;
            if (!down)
                break;
            yield return null;
        }
        if (capturing == w)
            capturing = null;
    }
}

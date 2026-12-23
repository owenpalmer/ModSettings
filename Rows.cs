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
/// Fills the settings modal's list (one row per setting of the clicked mod; the Mods page's cards are
/// <see cref="ModCards"/>) and holds row helpers both use. Setting rows by type:
///   bool                       -> toggle (the game's MMO-style toggle button)
///   KeyCode / KeyboardShortcut -> a button with the key; click it, then press another (modifiers held count for shortcuts)
///   enum                       -> a dropdown
///   int / float / double       -> a slider and a box to type in (an int without a range: a button, whose left half
///                                 decreases it and right half increases it)
/// Other types (strings, dictionaries, ...) are left to ConfigurationManager (F1).
/// </summary>
internal static class Rows
{
    internal static readonly Color HeaderColor = new(0.839f, 0.616f, 0.267f); // the selected tab's gold
    internal static readonly Color DisabledColor = new(0.6f, 0.6f, 0.6f);

    // A row: [name ..... control], the control in the right part of the row whatever its type, so columns line up.
    private const float Height = 52, Gap = 14;
    private const float Pad = 8, NameShare = 0.44f; // of the row's width
    private const float DropdownHeight = 42;

    // The reset button: the game's own reset arrow (Options atlas), orange while the mouse is over it.
    private const string ResetSprite = "BtnDWDragonsOptionsResetUp", ResetHoverSprite = "BtnDWDragonsOptionsResetHighlight";
    private const float ResetSize = 30, ResetGap = 6; // the gap to the control; the name gives up ResetSize + ResetGap

    private static KAUIMenu settingsMenu;
    private static readonly Dictionary<ConfigEntryBase, SettingRow> rows = new();
    private static readonly Dictionary<KAWidget, SettingRow> buttonRows = new(); // rows whose control is the row's own button
    private static ConfigFile watched; // the popup's mod's config, whose changes the rows follow
    private static KAWidget capturing;
    private static string popupMod; // the GUID of the mod whose settings are in the popup

    /// <summary>A setting's row in the popup: <see cref="Show"/> puts the entry's value in the row's control, and the reset
    /// button shows while the value isn't the default. <see cref="Refresh"/> runs after every change, ours or anyone's.</summary>
    private sealed class SettingRow
    {
        public ConfigEntryBase Entry;
        public KAWidget Widget;
        public Action Show;
        public GameObject Reset;

        public void Refresh()
        {
            if (Widget == null)
                return;
            Show?.Invoke();
            if (Reset != null)
                Reset.SetActive(!IsDefault(Entry));
        }
    }

    // Every key except "None" and mouse buttons (the click that starts capturing is a mouse button).
    private static readonly KeyCode[] CapturableKeys = ((KeyCode[])Enum.GetValues(typeof(KeyCode)))
        .Where(k => k != KeyCode.None && (k < KeyCode.Mouse0 || k > KeyCode.Mouse6)).Distinct().ToArray();
    private static readonly KeyCode[] Modifiers =
        { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt };

    // Closing the window ends the capture without a word: the coroutine stops with its list.
    public static bool IsCapturing => capturing != null && capturing.gameObject.activeInHierarchy;

    /// <summary>True while one of our value boxes has keyboard focus.</summary>
    public static bool IsTyping()
    {
        GameObject selected = UICamera.selectedObject;
        return UICamera.inputHasFocus && selected != null && settingsMenu != null && selected.transform.IsChildOf(settingsMenu.transform);
    }

    public static bool AnyListVisible() =>
        (ModCards.Menu != null && ModCards.Menu.gameObject.activeInHierarchy) ||
        (settingsMenu != null && settingsMenu.gameObject.activeInHierarchy);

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
        Lists.SetRows(m, Height, Gap);
        rows.Clear();
        buttonRows.Clear();
        settingsMenu = m;
        popupMod = plugin.Metadata.GUID;
        capturing = null;
        Watch(plugin.Instance?.Config);
        KAWidget button = templates.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        KAWidget toggle = templates.Find("BtnMMO").GetComponent<KAWidget>();
        // The Settings window's own sprite sheet has the reset arrow (not under Anchor-Center); any loaded one with it will do.
        UIAtlas resetAtlas = center.parent.GetComponentsInChildren<UISprite>(true).Select(s => s.atlas)
                                 .FirstOrDefault(a => a != null && a.GetSprite(ResetSprite) != null)
                             ?? Resources.FindObjectsOfTypeAll<UIAtlas>().FirstOrDefault(a => a.GetSprite(ResetSprite) != null);

        // Headers per config section; a mod with a single section (e.g. UnityExplorer) is split into
        // Settings and Keybinds instead.
        List<ConfigEntryBase> entries = EditableEntries(plugin).ToList();
        var groups = entries.Select(e => e.Definition.Section).Distinct().Count() > 1
            ? entries.GroupBy(e => e.Definition.Section).ToList()
            : entries.GroupBy(e => IsKey(e.SettingType) ? "Keybinds" : "Settings").OrderBy(g => g.Key == "Keybinds").ToList();

        void AddSetting(ConfigEntryBase entry)
        {
            string name = $"Setting_{entry.Definition.Section}_{entry.Definition.Key}";
            SettingRow row;
            if (sliderTemplate != null && SliderRange(entry) is { } range)
                row = AddSliderRow(m, button, sliderTemplate, fieldStyle, name, entry, range);
            else if (entry.SettingType.IsEnum && !IsKey(entry.SettingType) && dropdownTemplate != null && optionTemplate != null) // KeyCode is an enum too
                row = AddDropdownRow(m, button, dropdownTemplate, optionTemplate, name, entry);
            else
            {
                KAWidget w = AddButtonRow(m, entry.SettingType == typeof(bool) ? toggle : button, name, entry);
                row = new SettingRow { Entry = entry, Widget = w, Show = () =>
                {
                    if (w is KAToggleButton t)
                        t.SetChecked((bool)entry.BoxedValue);
                    if (capturing != w) // it says "press a key" meanwhile
                        w.SetText(Value(entry));
                } };
                buttonRows[w] = row;
            }
            rows[entry] = row;
            if (resetAtlas != null)
                row.Reset = AddResetButton(m, row, resetAtlas);
            row.Refresh();
        }

        // Each section gets a column; from the third on, they go under whichever is shorter. With only one there's
        // nothing to tell apart: no header, and it's split over the columns.
        var columns = Enumerable.Range(0, Lists.Columns(m)).Select(_ => new List<Action>()).ToArray();
        if (groups.Count == 1)
        {
            int perColumn = Mathf.CeilToInt((float)entries.Count / columns.Length);
            for (int i = 0; i < entries.Count; i++)
            {
                ConfigEntryBase entry = entries[i];
                columns[i / perColumn].Add(() => AddSetting(entry));
            }
        }
        else
        {
            foreach (var group in groups)
            {
                List<Action> column = columns.OrderBy(c => c.Count).First(); // the leftmost of equals
                column.Add(() => AddText(m, button, "Header_" + group.Key, group.Key, HeaderColor));
                column.AddRange(group.Select(entry => (Action)(() => AddSetting(entry))));
            }
        }
        // The grid fills up row by row, so add them across.
        for (int row = 0; row < columns.Max(c => c.Count); row++)
            foreach (List<Action> column in columns)
                if (row < column.Count)
                    column[row]();
                else
                    AddText(m, button, "Empty", "", HeaderColor);
        m.GetComponent<UIScrollView>().ResetPosition();
    }

    /// <summary>KAUIMenu.ButtonClicked prefix: the scrollbar's arrows move it by a fixed fraction, 10% by default. In our
    /// lists that's one row.</summary>
    internal static void ArrowStepPrefix(KAUIMenu __instance)
    {
        if (__instance != settingsMenu && __instance != ModCards.Menu)
            return;
        UIPanel panel = __instance.GetComponent<UIPanel>();
        float view = panel.baseClipRegion.w - 2 * panel.clipSoftness.y;
        float hidden = __instance.GetComponent<UIScrollView>().bounds.size.y - view;
        float row = __instance.GetComponentInChildren<KAUIMenuGrid>(true).cellHeight;
        __instance._ScrollDelta = hidden > row ? row / hidden : 1;
    }

    internal static IEnumerable<ConfigEntryBase> EditableEntries(PluginInfo info)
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

    internal static KAWidget AddButton(UiSettingsMenu m, KAWidget template, string name, string text)
    {
        KAWidget w = m.DuplicateWidget(template, UIAnchor.Side.Center);
        w.name = name;
        Stretch(w, Lists.RowWidth(m));
        // The MMO template carries "Turn On"/"Turn Off" tooltips; ours shouldn't.
        AtlasManager.RemoveReference(w._TooltipInfo?._Atlas); // the widget counted it when it woke up (see Lists.Count)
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
    private static SettingRow AddSliderRow(UiSettingsMenu m, KAWidget template, Transform sliderTemplate, UISprite fieldStyle, string name,
                                           ConfigEntryBase entry, (double min, double max, bool whole) range)
    {
        KAWidget row = AddButton(m, template, name, entry.Definition.Key);
        row.transform.Find("Background")?.gameObject.SetActive(false);
        PlaceName(m, row.transform.Find("Label").GetComponent<UILabel>());
        (float left, float width) = ControlArea(m);
        const float gap = 14, boxWidth = 84;
        float track = width - gap - boxWidth;

        // Children of the row widget, so they register with the row rather than as list items.
        Transform s = Object.Instantiate(sliderTemplate.gameObject, row.transform).transform;
        s.name = "Slider";
        s.localScale = new Vector3(0.8f, 0.8f, 1);
        s.localPosition = new Vector3(left, 0, 0); // the track's pivot is its left end
        UISlider slider = s.GetComponent<UISlider>();
        int length = (int)(track / s.localScale.x);
        slider.foregroundWidget.width += length - slider.backgroundWidget.width;
        slider.backgroundWidget.width = length;
        if (slider.backgroundWidget.GetComponent<BoxCollider>() is { } hit)
        {
            hit.size = new Vector3(length, hit.size.y, hit.size.z);
            hit.center = new Vector3(length / 2f, 0, 0);
        }
        UIInput box = AddValueBox(row.transform, new Vector3(left + width - boxWidth / 2, 0, 0), boxWidth, range.whole, fieldStyle);
        // Only this row shows while the slider is held (a press on the track or on the thumb).
        foreach (UIWidget part in new UIWidget[] { slider.backgroundWidget, slider.thumb != null ? slider.thumb.GetComponent<UIWidget>() : null })
            if (part != null)
                UIEventListener.Get(part.gameObject).onPress += (_, pressed) =>
                {
                    if (pressed)
                        ModsTab.Guard(() => Focus.Begin(row, popupMod, Focus.Pressed));
                };

        double span = range.max - range.min;
        // The Music slider template comes with a fixed step count; floats slide continuously (snapped to 1% below).
        slider.numberOfSteps = range.whole && span <= 200 ? (int)span + 1 : 0;
        // The value a slider position stands for: whole numbers, or 1% steps for floats. Within half a step of the default it's
        // the default, which the steps may miss, so sliding back gets there (and the reset button goes).
        double standard = Convert.ToDouble(entry.DefaultValue), step = range.whole ? 1 : span / 100;
        double ValueAt(float position)
        {
            double v = range.min + position * span;
            if (Math.Abs(v - standard) < step / 2)
                return standard;
            return Math.Round(range.whole ? Math.Round(v) : range.min + Math.Round((v - range.min) / step) * step, 4);
        }
        float PositionOf(double value) => Mathf.Clamp01((float)((value - range.min) / span));
        bool syncing = false; // setting a control from the value must not write back
        void Show()
        {
            syncing = true;
            double current = Convert.ToDouble(entry.BoxedValue);
            // Leave the thumb alone where it already stands for the value: while it's dragged, it's where the mouse put it.
            if (Mathf.Abs(slider.value - PositionOf(current)) >= 0.0005f && Math.Abs(ValueAt(slider.value) - current) > 1e-5 * Math.Max(1, Math.Abs(current)))
                slider.value = PositionOf(current);
            if (box != null && !box.isSelected) // not while something is being typed in it
                box.value = Format(entry.BoxedValue);
            syncing = false;
        }

        EventDelegate.Add(slider.onChange, () =>
        {
            // NGUI also fires onChange on the slider's first frame (after our guard is off). Only write when
            // the slider has moved away from where the current value puts it; otherwise a typed value past
            // the slider's end (thumb pinned at max) would be clamped back on every visit.
            double current = Convert.ToDouble(entry.BoxedValue);
            if (syncing || Mathf.Abs(slider.value - PositionOf(current)) < 0.0005f)
                return;
            Set(entry, Convert.ChangeType(ValueAt(slider.value), entry.SettingType)); // the row's Refresh shows it in the box
        });
        var settingRow = new SettingRow { Entry = entry, Widget = row, Show = Show };
        if (box == null)
            return settingRow;
        void Commit()
        {
            if (double.TryParse(box.value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double typed))
                Set(entry, Convert.ChangeType(range.whole ? Math.Round(typed) : typed, entry.SettingType)); // BepInEx clamps to AcceptableValues
            box.value = Format(entry.BoxedValue); // also undoes what couldn't be read
        }
        EventDelegate.Add(box.onSubmit, Commit);
        // Leaving the box counts as Enter. From the list's own events: the game's UI camera doesn't pass a widget's on, so a
        // UIEventListener on the box never hears of it.
        KAWidget edit = box.GetComponent<KAWidget>();
        m.pEvents.OnSelect += (w, selected) => { if (!selected && w == edit) Commit(); };
        return settingRow;
    }

    /// <summary>The game's reset arrow, just left of the row's control: a click puts the default back. <see cref="SettingRow.Refresh"/>
    /// shows it while the value isn't the default. A plain sprite with a collider, not a KAWidget, so NGUI's own events reach it.</summary>
    private static GameObject AddResetButton(UiSettingsMenu m, SettingRow row, UIAtlas atlas)
    {
        var go = new GameObject("Reset") { layer = row.Widget.gameObject.layer };
        go.transform.SetParent(row.Widget.transform, false);
        go.transform.localPosition = new Vector3(ControlArea(m).left - ResetGap - ResetSize / 2, 0, 0);
        UISprite sprite = go.AddComponent<UISprite>();
        sprite.atlas = atlas;
        sprite.spriteName = ResetSprite;
        sprite.width = sprite.height = (int)ResetSize;
        sprite.depth = 6; // above the row's background and the controls' parts
        go.AddComponent<BoxCollider>().size = new Vector3(ResetSize + 8, ResetSize + 8, 1);
        go.AddComponent<UIDragScrollView>().scrollView = m.GetComponent<KAUIDraggablePanel>();
        UIEventListener events = UIEventListener.Get(go);
        events.onHover += (_, over) => sprite.spriteName = over ? ResetHoverSprite : ResetSprite;
        events.onClick += _ => ModsTab.Guard(() =>
        {
            if (capturing == row.Widget)
                capturing = null; // ends the key capture; the row shows the default
            Set(row.Entry, row.Entry.DefaultValue);
            sprite.spriteName = ResetSprite; // it's gone before the mouse leaves it
        });
        Lists.Count(go); // the row is awake already: count the sprite sheet for it
        return go;
    }

    private static bool IsDefault(ConfigEntryBase e)
    {
        object value = e.BoxedValue, standard = e.DefaultValue;
        if (Equals(value, standard))
            return true;
        if (value is float or double && standard is float or double)
        {
            double a = Convert.ToDouble(value), b = Convert.ToDouble(standard);
            return Math.Abs(a - b) <= 1e-6 * Math.Max(1, Math.Abs(b));
        }
        try { return TomlTypeConverter.ConvertToString(value, e.SettingType) == TomlTypeConverter.ConvertToString(standard, e.SettingType); }
        catch { return false; }
    }

    /// <summary>Follows changes to the popup's mod's settings, from anywhere (F1, the mod itself, another mod), in the rows.</summary>
    private static void Watch(ConfigFile config)
    {
        Unwatch();
        watched = config;
        if (config != null)
            config.SettingChanged += OnSettingChanged;
    }

    internal static void Unwatch()
    {
        if (watched != null)
            watched.SettingChanged -= OnSettingChanged;
        watched = null;
    }

    private static void OnSettingChanged(object sender, SettingChangedEventArgs e)
    {
        if (settingsMenu == null) // the popup is gone (a hot reload's previous version stops listening here)
        {
            e.ChangedSetting.ConfigFile.SettingChanged -= OnSettingChanged; // the sender is the entry
            return;
        }
        if (rows.TryGetValue(e.ChangedSetting, out SettingRow row))
            ModsTab.Guard(row.Refresh);
    }

    /// <summary>Where a row's control goes, from the row's middle.</summary>
    private static (float left, float width) ControlArea(UiSettingsMenu m)
    {
        float row = Lists.RowWidth(m), width = row * (1 - NameShare) - Pad;
        return (row / 2 - Pad - width, width);
    }

    /// <summary>A setting's name, in the left part of its row; long ones take two lines, then shrink.</summary>
    private static void PlaceName(UiSettingsMenu m, UILabel label)
    {
        float row = Lists.RowWidth(m);
        int width = (int)(row * NameShare - Pad - 12 - ResetSize - ResetGap); // the reset button's place stays free
        label.pivot = UIWidget.Pivot.Left;
        label.alignment = NGUIText.Alignment.Left;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.maxLineCount = 2;
        label.fontSize = 22;
        label.width = width;
        label.height = (int)Height;
        label.transform.localPosition = new Vector3(-row / 2 + Pad, 0, 0);
    }

    /// <summary>[name ..... [value]]: the row's button, shrunk to the control's place, says the value; its name is a label beside it.</summary>
    private static KAWidget AddButtonRow(UiSettingsMenu m, KAWidget template, string name, ConfigEntryBase entry)
    {
        KAWidget w = AddButton(m, template, name, Value(entry));
        (float left, float width) = ControlArea(m);
        var middle = new Vector3(left + width / 2, 0, 0);
        UILabel value = w.transform.Find("Label").GetComponent<UILabel>();
        UILabel title = Object.Instantiate(value.gameObject, w.transform).GetComponent<UILabel>();
        title.name = "Name";
        title.textID = 0;
        title.text = entry.Definition.Key;
        title.ResetEnglishText();
        PlaceName(m, title);
        Lists.Count(title.gameObject);

        value.overflowMethod = UILabel.Overflow.ShrinkContent;
        value.maxLineCount = 1;
        value.width = (int)width - 40;
        value.height = (int)Height - 14;
        value.transform.localPosition = middle;
        UISprite background = w.transform.Find("Background").GetComponent<UISprite>();
        background.width = (int)width;
        background.height = (int)Height;
        background.transform.localPosition = middle;
        BoxCollider hit = w.GetComponent<BoxCollider>();
        hit.size = new Vector3(width, Height, 1);
        hit.center = middle;
        return w;
    }

    /// <summary>[name ........ [value v]]: a dropdown (<see cref="AddDropdown"/>) of the enum's names.</summary>
    private static SettingRow AddDropdownRow(UiSettingsMenu m, KAWidget template, Transform dropdownTemplate, Transform optionTemplate,
                                             string name, ConfigEntryBase entry)
    {
        KAWidget row = AddButton(m, template, name, entry.Definition.Key);
        row.transform.Find("Background")?.gameObject.SetActive(false);
        PlaceName(m, row.transform.Find("Label").GetComponent<UILabel>());
        (float left, float boxWidth) = ControlArea(m);

        Array values = Enum.GetValues(entry.SettingType);
        string[] names = values.Cast<object>().Select(v => v.ToString()).ToArray();
        // A child of the row widget, so it registers with the row rather than as a list item.
        KAWidget valueBox = AddDropdown(row.transform, dropdownTemplate, optionTemplate, new Vector3(left + boxWidth / 2, 0, 0), boxWidth,
                                        m.GetComponent<UIPanel>().depth + 3, names, Array.IndexOf(values, entry.BoxedValue), entry.Definition.Key,
                                        i => Set(entry, values.GetValue(i)), m); // the row's Refresh shows it in the box
        return new SettingRow { Entry = entry, Widget = row, Show = () => valueBox.SetText(entry.BoxedValue?.ToString() ?? "") };
    }

    /// <summary>A copy of the Graphics settings' dropdown (UiGraphicSettingItem, whose Update closes the list on Cancel or a
    /// click elsewhere): a box saying the choice, <paramref name="width"/> wide, whose options list sorts at
    /// <paramref name="depth"/>. Returns the box, whose text is the choice. <paramref name="chosen"/> gets the index picked;
    /// <paramref name="host"/> runs a coroutine that closes the list once it has started.</summary>
    internal static KAWidget AddDropdown(Transform parent, Transform dropdownTemplate, Transform optionTemplate, Vector3 position, float boxWidth,
                                         int depth, string[] options, int current, string name, Action<int> chosen,
                                         MonoBehaviour host)
    {
        Transform item = Object.Instantiate(dropdownTemplate.gameObject, parent).transform;
        item.name = "Dropdown";
        item.localPosition = position;
        var setting = item.GetComponent<UiGraphicSettingItem>();
        setting.Init(default, name); // wires the close-on-click-elsewhere behaviour
        setting.SetVisibility(true); // the template is a hidden widget, which disables everything under it

        item.Find("TxtOption")?.gameObject.SetActive(false); // the row label names the setting
        Transform valueBox = item.Find("TxtSetting");
        UISprite boxBg = valueBox.Find("Background").GetComponent<UISprite>();
        boxBg.width = (int)boxWidth;
        boxBg.height = (int)DropdownHeight;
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
        arrowCol.size = new Vector3(boxWidth, DropdownHeight, 1);

        // The list: above whatever is under it, as wide as the box, using a widened option template.
        KAUIDropDownMenu dropdown = item.GetComponentInChildren<KAUIDropDownMenu>(true);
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

        var indices = new Dictionary<KAWidget, int>();
        for (int i = 0; i < options.Length; i++)
        {
            KAWidget w = dropdown.AddWidget(options[i]);
            w.SetText(options[i]);
            indices[w] = i;
        }
        KAWidget box = valueBox.GetComponent<KAWidget>();
        box.SetText(current >= 0 && current < options.Length ? options[current] : "");
        // Start closed. The new list and options run Start on the next frame and show themselves (and
        // UpdateState(false) is a no-op while the list already counts as hidden), so close it afterwards.
        host.StartCoroutine(CloseAfterStart(dropdown)); // something active: the dropdown may be on a page not yet shown
        dropdown.onItemSelected += (w, _) =>
        {
            if (indices.TryGetValue(w, out int i))
                ModsTab.Guard(() => chosen(i));
        };
        return box;
    }

    /// <summary>KAUIDropDownMenu.UpdateState postfix, for the dropdowns in our popup: puts the options under the box, or above
    /// it where the settings list would cut them off. Closed, they shouldn't add to what the list can scroll to.</summary>
    internal static void DropdownPostfix(KAUIDropDownMenu __instance, bool isDropped)
    {
        Transform options = __instance.transform.parent;
        bool inPopup = settingsMenu != null && __instance.transform.IsChildOf(settingsMenu.transform);
        if (!inPopup && options?.parent?.parent?.name != ModsTab.HeaderName)
            return;
        UIPanel panel = __instance.GetComponent<UIPanel>();
        panel.enabled = isDropped;
        if (inPopup)
            settingsMenu.GetComponent<UIScrollView>().InvalidateBounds();
        if (!isDropped)
            return;
        Vector4 clip = panel.baseClipRegion;
        float height = Mathf.Min(clip.w, __instance.GetNumItems() * __instance.GetComponentInChildren<KAUIMenuGrid>(true).cellHeight);
        bool fits = true; // the Mods page's are at its top
        if (inPopup)
        {
            Transform view = settingsMenu.transform.parent; // the list itself moves when it scrolls
            float bottom = view.InverseTransformPoint(options.parent.position).y - DropdownHeight / 2 - height;
            fits = bottom > -settingsMenu.GetComponent<UIPanel>().baseClipRegion.w / 2;
        }
        float top = panel.transform.localPosition.y + panel.clipOffset.y + clip.y + clip.w / 2; // the first option's, in their holder
        options.localPosition = new Vector3(options.localPosition.x, (fits ? -DropdownHeight / 2 : DropdownHeight / 2 + height) - top,
                                            options.localPosition.z);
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
                AtlasManager.RemoveReference(bg.atlas); // counted when the box woke up (see Lists.Count)
                bg.atlas = AtlasManager.AddReference(fieldStyle.atlas);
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

    /// <summary>A cell that's only text (a header, or nothing): no button look, and it can't be clicked.</summary>
    private static void AddText(UiSettingsMenu m, KAWidget template, string name, string text, Color color)
    {
        KAWidget w = AddButton(m, template, name, text);
        w.transform.Find("Background")?.gameObject.SetActive(false);
        BoxCollider col = w.GetComponent<BoxCollider>();
        if (col != null)
            col.enabled = false;
        SetLabelColor(w, color);
    }

    internal static void SetLabelColor(KAWidget w, Color color)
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

    /// <summary>Changes a setting, saves it and notes when its mod was configured. BepInEx's own entries save themselves; the ones another mod made (Config
    /// Tweaks' for First Person) only change, and would be back to the old value after a restart.</summary>
    private static void Set(ConfigEntryBase entry, object value)
    {
        entry.BoxedValue = value;
        if (popupMod != null)
            Settings.MarkConfigured(popupMod); // for the Mods page's Recent order
        if (entry.GetType().Assembly != typeof(ConfigEntryBase).Assembly && entry.ConfigFile.SaveOnConfigSet)
            entry.ConfigFile.Save();
        // SettingChanged did this already for BepInEx's entries, but not for those another mod made; once more is harmless.
        if (rows.TryGetValue(entry, out SettingRow row))
            row.Refresh();
    }

    private static string Value(ConfigEntryBase e) => e.BoxedValue switch
    {
        bool b => b ? "ON" : "OFF",
        float or double or int => $"<  {Format(e.BoxedValue)}  >",
        null => "none",
        object v => v.ToString(),
    };

    private static string Format(object number) => number is float or double
        ? Convert.ToDouble(number).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
        : number.ToString();

    // ------------------------------------------------------------------ clicks

    // KAUIMenu.OnClick postfix; ignores every menu but ours.
    internal static void OnMenuClickPostfix(KAUIMenu __instance, KAWidget inWidget)
    {
        if (inWidget == null)
            return;
        if (__instance == ModCards.Menu)
            ModsTab.Guard(() => ModCards.OnClick(inWidget));
        else if (__instance == settingsMenu && buttonRows.TryGetValue(inWidget, out SettingRow row))
            ModsTab.Guard(() => OnSettingClicked(inWidget, row.Entry));
    }

    private static void OnSettingClicked(KAWidget w, ConfigEntryBase entry)
    {
        object value = entry.BoxedValue;
        Type type = entry.SettingType;
        if (value is bool b)
        {
            Set(entry, !b); // the row's Refresh checks the toggle and says ON/OFF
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
            Set(entry, values.GetValue((Array.IndexOf(values, value) + 1) % values.Length));
        }
        else
        {
            Step(w, entry);
        }
        Focus.Begin(w, popupMod, Focus.Hovering(w)); // only this row, until the mouse leaves it
    }

    /// <summary>Numbers: the click's side of the button decides the direction.</summary>
    private static void Step(KAWidget w, ConfigEntryBase entry)
    {
        Camera cam = UICamera.currentCamera != null ? UICamera.currentCamera : NGUITools.FindCameraForLayer(w.gameObject.layer);
        float localX = w.transform.InverseTransformPoint(cam.ScreenToWorldPoint(UICamera.lastEventPosition)).x
                       - w.GetComponent<BoxCollider>().center.x;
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
        Set(entry, Convert.ChangeType(next, type));
    }

    private static IEnumerator CaptureKey(KAWidget w, ConfigEntryBase entry)
    {
        KAWidget previous = capturing; // only one row captures at a time
        capturing = w;
        if (previous != null && buttonRows.TryGetValue(previous, out SettingRow previousRow))
            previousRow.Refresh();
        w.SetText("press a key (Esc cancels)");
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
                    Set(entry, entry.SettingType == typeof(KeyboardShortcut) ? new KeyboardShortcut(pressed, held) : pressed);
                released = pressed;
                break;
            }
            yield return null;
        }
        if (w != null)
            w.SetText(Value(entry));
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

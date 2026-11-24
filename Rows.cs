using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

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

    private static KAUIMenu modsMenu, settingsMenu;
    private static readonly Dictionary<KAWidget, PluginInfo> modRows = new();
    private static readonly Dictionary<KAWidget, ConfigEntryBase> settingRows = new();
    private static KAWidget capturing;

    // Every key except "None" and mouse buttons (the click that starts capturing is a mouse button).
    private static readonly KeyCode[] CapturableKeys = ((KeyCode[])Enum.GetValues(typeof(KeyCode)))
        .Where(k => k != KeyCode.None && (k < KeyCode.Mouse0 || k > KeyCode.Mouse6)).Distinct().ToArray();
    private static readonly KeyCode[] Modifiers =
        { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt };

    public static bool AnyListVisible() =>
        (modsMenu != null && modsMenu.gameObject.activeInHierarchy) ||
        (settingsMenu != null && settingsMenu.gameObject.activeInHierarchy);

    // ------------------------------------------------------------------ the Mods page

    public static void PopulateMods(UiSettingsMenu m, Transform templates)
    {
        m.ClearItems();
        modRows.Clear();
        modsMenu = m;
        KAWidget template = templates.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        foreach (PluginInfo info in Chainloader.PluginInfos.Values.OrderBy(p => p.Metadata.Name))
        {
            if (info.Instance == null || info.Metadata.GUID == Plugin.Guid)
                continue;
            int count = EditableEntries(info).Count();
            string detail = count == 0 ? "no in-game settings" : count == 1 ? "1 setting" : $"{count} settings";
            KAWidget w = AddButton(m, template, $"ModRow_{info.Metadata.GUID}", $"{info.Metadata.Name}   v{info.Metadata.Version}   ({detail})");
            if (count > 0)
                modRows[w] = info;
            else
                Disable(w);
        }
    }

    // ------------------------------------------------------------------ the settings modal

    public static void PopulateSettings(UiSettingsMenu m, Transform templates, PluginInfo plugin)
    {
        m.ClearItems();
        settingRows.Clear();
        settingsMenu = m;
        capturing = null;
        KAWidget button = templates.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        KAWidget toggle = templates.Find("BtnMMO").GetComponent<KAWidget>();

        var bySection = EditableEntries(plugin).GroupBy(e => e.Definition.Section).ToList();
        foreach (var section in bySection)
        {
            if (bySection.Count > 1)
                AddHeader(m, button, section.Key);
            foreach (ConfigEntryBase entry in section)
            {
                KAWidget w = AddButton(m, entry.SettingType == typeof(bool) ? toggle : button,
                                       $"Setting_{entry.Definition.Section}_{entry.Definition.Key}", Label(entry));
                settingRows[w] = entry;
                if (w is KAToggleButton t)
                    t.SetChecked((bool)entry.BoxedValue);
            }
        }
        m.GetComponent<UIScrollView>().ResetPosition();
    }

    private static IEnumerable<ConfigEntryBase> EditableEntries(PluginInfo info)
    {
        ConfigFile config = info.Instance.Config;
        return config.Keys.Select(k => config[k]).Where(IsEditable);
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

    private static string Format(object number) => number is float or double ? Convert.ToDouble(number).ToString("0.###") : number.ToString();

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
        else if (type == typeof(KeyCode) || type == typeof(KeyboardShortcut))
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

        while (capturing == w)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
                break;
            KeyCode pressed = CapturableKeys.FirstOrDefault(Input.GetKeyDown);
            if (pressed != KeyCode.None)
            {
                if (entry.SettingType == typeof(KeyboardShortcut))
                    entry.BoxedValue = new KeyboardShortcut(pressed, Modifiers.Where(k => k != pressed && Input.GetKey(k)).ToArray());
                else
                    entry.BoxedValue = pressed;
                break;
            }
            yield return null;
        }
        if (capturing == w)
            capturing = null;
        if (w != null)
            w.SetText(Label(entry));
    }
}

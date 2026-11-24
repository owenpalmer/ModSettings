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
/// The rows on the Mods page: a header per plugin, then one wide game-styled button per setting.
///   bool                  -> toggle (the game's MMO-style toggle button)
///   KeyCode / KeyboardShortcut -> click, then press a key (modifiers held count for shortcuts)
///   enum                  -> click to cycle values
///   int / float / double  -> click the left half to decrease, the right half to increase
/// Other types (strings, dictionaries, ...) are left to ConfigurationManager (F1).
/// </summary>
internal static class Rows
{
    private const int Width = 580;
    private static readonly Color HeaderColor = new(0.839f, 0.616f, 0.267f); // the selected tab's gold

    private sealed class Row
    {
        public ConfigEntryBase Entry;
        public bool ShowSection;
    }

    private static readonly Dictionary<KAWidget, Row> rows = new();
    private static KAUIMenu menu;
    private static KAWidget capturing;

    // Every key except "None" and mouse buttons (the click that starts capturing is a mouse button).
    private static readonly KeyCode[] CapturableKeys = ((KeyCode[])Enum.GetValues(typeof(KeyCode)))
        .Where(k => k != KeyCode.None && (k < KeyCode.Mouse0 || k > KeyCode.Mouse6)).Distinct().ToArray();
    private static readonly KeyCode[] Modifiers =
        { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt };

    public static void Populate(UiSettingsMenu m, Transform templates)
    {
        m.ClearItems();
        rows.Clear();
        menu = m;
        capturing = null;
        var headerTemplate = templates.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        var toggleTemplate = templates.Find("BtnMMO").GetComponent<KAWidget>();

        foreach (PluginInfo info in Chainloader.PluginInfos.Values.OrderBy(p => p.Metadata.Name))
        {
            if (info.Instance == null || info.Metadata.GUID == Plugin.Guid)
                continue;
            ConfigFile config = info.Instance.Config;
            List<ConfigEntryBase> entries = config.Keys.Select(k => config[k]).Where(IsEditable).ToList();
            if (entries.Count == 0)
                continue;

            AddHeader(m, headerTemplate, $"{info.Metadata.Name}  v{info.Metadata.Version}");
            bool showSection = entries.Select(e => e.Definition.Section).Distinct().Count() > 1;
            foreach (ConfigEntryBase entry in entries)
                AddRow(m, entry.SettingType == typeof(bool) ? toggleTemplate : headerTemplate, entry, showSection);
        }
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

    private static void AddHeader(UiSettingsMenu m, KAWidget template, string text)
    {
        KAWidget w = m.DuplicateWidget(template, UIAnchor.Side.Center);
        w.name = "ModHeader_" + text;
        Stretch(w);
        w.transform.Find("Background")?.gameObject.SetActive(false);
        BoxCollider col = w.GetComponent<BoxCollider>();
        if (col != null)
            col.enabled = false;
        m.AddWidget(w);
        w.SetVisibility(true);
        w.SetText(text);
        UILabel label = w.transform.Find("Label")?.GetComponent<UILabel>();
        if (label != null)
            label.color = HeaderColor;
    }

    private static void AddRow(UiSettingsMenu m, KAWidget template, ConfigEntryBase entry, bool showSection)
    {
        KAWidget w = m.DuplicateWidget(template, UIAnchor.Side.Center);
        w.name = $"ModRow_{entry.Definition.Section}_{entry.Definition.Key}";
        Stretch(w);
        var row = new Row { Entry = entry, ShowSection = showSection };
        rows[w] = row;
        m.AddWidget(w);
        w.SetVisibility(true);
        if (w is KAToggleButton toggle)
            toggle.SetChecked((bool)entry.BoxedValue);
        w.SetText(Label(row));
    }

    /// <summary>Widens a 280 px settings button to the full page width; hides its icon.</summary>
    private static void Stretch(KAWidget w)
    {
        UISprite bg = w.transform.Find("Background")?.GetComponent<UISprite>();
        if (bg != null)
            bg.width = Width;
        BoxCollider col = w.GetComponent<BoxCollider>();
        if (col != null)
            col.size = new Vector3(Width, col.size.y, col.size.z);
        UILabel label = w.transform.Find("Label")?.GetComponent<UILabel>();
        if (label != null)
        {
            label.width = Width - 60;
            label.transform.localPosition = new Vector3(0, label.transform.localPosition.y, 0);
        }
        foreach (string icon in new[] { "IcoMMO", "Icon" })
            w.transform.Find(icon)?.gameObject.SetActive(false);
    }

    private static string Label(Row r, string valueOverride = null)
    {
        ConfigDefinition d = r.Entry.Definition;
        string name = r.ShowSection ? $"{d.Section}: {d.Key}" : d.Key;
        string value = valueOverride ?? r.Entry.BoxedValue switch
        {
            bool b => b ? "ON" : "OFF",
            float or double or int => $"<  {Format(r.Entry.BoxedValue)}  >",
            null => "none",
            object v => v.ToString(),
        };
        return $"{name}   {value}";
    }

    private static string Format(object number) => number is float or double ? Convert.ToDouble(number).ToString("0.###") : number.ToString();

    // KAUIMenu.OnClick postfix; ignores every menu but ours.
    internal static void OnMenuClickPostfix(KAUIMenu __instance, KAWidget inWidget)
    {
        if (__instance != menu || inWidget == null || !rows.TryGetValue(inWidget, out Row row))
            return;
        ModsTab.Guard(() =>
        {
            object value = row.Entry.BoxedValue;
            Type type = row.Entry.SettingType;
            if (value is bool b)
            {
                row.Entry.BoxedValue = !b;
                (inWidget as KAToggleButton)?.SetChecked(!b);
            }
            else if (type == typeof(KeyCode) || type == typeof(KeyboardShortcut))
            {
                if (capturing == inWidget)
                    capturing = null; // clicking again cancels
                else
                    menu.StartCoroutine(CaptureKey(inWidget, row));
                return;
            }
            else if (type.IsEnum)
            {
                Array values = Enum.GetValues(type);
                int i = Array.IndexOf(values, value);
                row.Entry.BoxedValue = values.GetValue((i + 1) % values.Length);
            }
            else
            {
                Step(inWidget, row);
            }
            inWidget.SetText(Label(row));
        });
    }

    /// <summary>Numbers: the click's side of the button decides the direction.</summary>
    private static void Step(KAWidget w, Row row)
    {
        Camera cam = UICamera.currentCamera != null ? UICamera.currentCamera : NGUITools.FindCameraForLayer(w.gameObject.layer);
        float localX = w.transform.InverseTransformPoint(cam.ScreenToWorldPoint(UICamera.lastEventPosition)).x;
        int direction = localX < 0 ? -1 : 1;

        Type type = row.Entry.SettingType;
        double current = Convert.ToDouble(row.Entry.BoxedValue);
        AcceptableValueBase range = row.Entry.Description.AcceptableValues;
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
        row.Entry.BoxedValue = Convert.ChangeType(next, type);
    }

    private static IEnumerator CaptureKey(KAWidget w, Row row)
    {
        if (capturing != null && rows.TryGetValue(capturing, out Row previous))
            capturing.SetText(Label(previous)); // only one row captures at a time
        capturing = w;
        w.SetText(Label(row, "press a key...  (Esc cancels)"));
        yield return null; // skip the frame of the click itself

        while (capturing == w)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
                break;
            KeyCode pressed = CapturableKeys.FirstOrDefault(Input.GetKeyDown);
            if (pressed != KeyCode.None)
            {
                if (row.Entry.SettingType == typeof(KeyboardShortcut))
                {
                    KeyCode[] held = Modifiers.Where(k => k != pressed && Input.GetKey(k)).ToArray();
                    row.Entry.BoxedValue = new KeyboardShortcut(pressed, held);
                }
                else
                {
                    row.Entry.BoxedValue = pressed;
                }
                break;
            }
            yield return null;
        }
        if (capturing == w)
            capturing = null;
        if (w != null)
            w.SetText(Label(row));
    }
}

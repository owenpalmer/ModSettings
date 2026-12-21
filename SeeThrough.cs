using System;
using System.Reflection;
using BepInEx;
using UnityEngine;

namespace SoDMods.ModSettings;

/// <summary>
/// For mods whose settings change what the game looks like: while their settings are open, both windows' backgrounds are
/// hidden, leaving the settings, their close button and the scrollbar over the game. A mod asks for it with a bool named
/// <see cref="MemberName"/> on its plugin class.
/// </summary>
internal static class SeeThrough
{
    /// <summary>A bool constant, field or property (any visibility, static or not), found by name so the mod needs no reference to us.</summary>
    public const string MemberName = "SeeThroughSettings";

    /// <summary>What the game puts over everything behind an open popup, normally a light dimming. This one can't be
    /// seen, but at zero NGUI would skip it and let clicks through to the game.</summary>
    public static readonly Color ClearMask = new(1, 1, 1, 0.02f);

    // the popup's own frame and its title (copies of the Hotkeys popup's)
    private static readonly string[] Backgrounds = { "Anchor-Center/DBBacking", "Anchor-Center/TxtHeading" };

    /// <summary>Whether this mod asks for it.</summary>
    public static bool Wanted(PluginInfo plugin)
    {
        if (plugin.Instance == null)
            return false;
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        try
        {
            Type t = plugin.Instance.GetType();
            object value = t.GetField(MemberName, any) is { } field ? field.GetValue(field.IsStatic ? null : plugin.Instance)
                : t.GetProperty(MemberName, any)?.GetValue(plugin.Instance, null);
            return value is true;
        }
        catch (Exception e) // the mod's property threw
        {
            ModsTab.Log.LogWarning($"{plugin.Metadata.Name}: {MemberName}: {(e.InnerException ?? e).Message}");
            return false;
        }
    }

    /// <summary>Hides or shows the Settings window behind the popup, and the popup's own background.</summary>
    public static void Set(UiOptions ui, Transform popup, bool on)
    {
        ui.transform.Find("Anchor-Center").gameObject.SetActive(!on);
        foreach (string name in Backgrounds)
            popup?.Find(name)?.gameObject.SetActive(!on);
    }
}

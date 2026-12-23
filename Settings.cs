using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;

namespace SoDMods.ModSettings;

internal enum ModOrder { Alphabetical, Recent }
internal enum ModFilter { All, Enabled, Disabled }

/// <summary>Our own settings, in BepInEx/config/sodmods.modsettings.cfg. The Mod Settings card's popup shows the ones it has a
/// control for, like any mod's, except those the Mods page has controls of its own for.</summary>
internal static class Settings
{
    public static ConfigEntry<bool> CompactView;
    public static ConfigEntry<ModOrder> Order;
    public static ConfigEntry<ModFilter> Filter;
    public static ConfigEntry<string> HiddenBackgrounds, LastConfigured;

    public static void Bind(ConfigFile config)
    {
        CompactView = config.Bind("Mods tab", "Compact view", true, "One line per mod, without its description.");
        Order = Bind(config, "Mods tab", "Order", ModOrder.Alphabetical,
            new ConfigDescription("The order of the mods: by name, or the most recently configured first. The dropdown at the top of the Mods tab.",
                                  null, new ConfigurationManagerAttributes { Browsable = false }));
        Filter = Bind(config, "Mods tab", "Show", ModFilter.All,
            new ConfigDescription("Which mods the list shows: all of them, the ones switched on, or the ones switched off. The dropdown at the top of the Mods tab.",
                                  null, new ConfigurationManagerAttributes { Browsable = false }));
        HiddenBackgrounds = config.Bind("Settings popups", "Background hidden for", "",
            "The mods (GUIDs, comma-separated) whose settings popup shows the game behind it: the eye in the popup's corner.");
        LastConfigured = config.Bind("Mods tab", "Last configured", "",
            new ConfigDescription("When each mod's settings were last changed in its popup (GUID=Unix time, comma-separated), for the Recent order.",
                                  null, new ConfigurationManagerAttributes { Browsable = false }));
    }

    /// <summary>When a mod's settings were last changed in its popup; DateTime.MinValue if never.</summary>
    public static DateTime Configured(string guid)
    {
        foreach (string pair in LastConfigured.Value.Split(','))
        {
            int eq = pair.LastIndexOf('=');
            if (eq > 0 && pair.Substring(0, eq).Trim() == guid && long.TryParse(pair.Substring(eq + 1), out long seconds))
                return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds);
        }
        return DateTime.MinValue;
    }

    /// <summary>Records that a mod's settings were changed just now.</summary>
    public static void MarkConfigured(string guid)
    {
        long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        IEnumerable<string> others = LastConfigured.Value.Split(',').Select(p => p.Trim())
                                                   .Where(p => p != "" && !p.StartsWith(guid + "="));
        LastConfigured.Value = string.Join(",", new[] { $"{guid}={now}" }.Concat(others).ToArray()); // saved at once
    }

    /// <summary>Binds a setting whose type is ours. After a hot reload the entry is still there with the previous version's type,
    /// a different one to .NET: replace it, keeping the value.</summary>
    private static ConfigEntry<T> Bind<T>(ConfigFile config, string section, string key, T value, ConfigDescription description)
    {
        var definition = new ConfigDefinition(section, key);
        string saved = null;
        if (config.ContainsKey(definition) && config[definition].SettingType != typeof(T))
        {
            saved = config[definition].GetSerializedValue();
            config.Remove(definition);
        }
        ConfigEntry<T> entry = config.Bind(definition, value, description);
        if (saved != null)
            entry.SetSerializedValue(saved);
        return entry;
    }
}

/// <summary>ConfigurationManager's convention (found by name): Browsable = false keeps a setting out of settings screens, ours
/// included.</summary>
internal sealed class ConfigurationManagerAttributes
{
    public bool? Browsable;
}

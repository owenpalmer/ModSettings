using BepInEx.Configuration;

namespace SoDMods.ModSettings;

/// <summary>Our own settings, in BepInEx/config/sodmods.modsettings.cfg. The Mod Settings card's popup shows the ones it has a
/// control for, like any mod's.</summary>
internal static class Settings
{
    public static ConfigEntry<bool> CompactView;
    public static ConfigEntry<string> HiddenBackgrounds;

    public static void Bind(ConfigFile config)
    {
        CompactView = config.Bind("Mods tab", "Compact view", true, "One line per mod, without its description.");
        HiddenBackgrounds = config.Bind("Settings popups", "Background hidden for", "",
            "The mods (GUIDs, comma-separated) whose settings popup shows the game behind it: the eye in the popup's corner.");
    }
}

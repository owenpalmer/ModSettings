using BepInEx;
using BepInEx.Bootstrap;

namespace SoDMods.ModSettings;

/// <summary>Adds a "Mods" tab to the game's Settings window for editing BepInEx plugin settings.</summary>
[BepInPlugin(Guid, Name, Version)]
public class Plugin : BaseUnityPlugin
{
    public const string Guid = "sodmods.modsettings";
    public const string Name = "Mod Settings";
    public const string Version = "0.3.0";

    private void Awake() => ModsTab.Install(Config);
}

/// <summary>Entry point for DevBridge hot reload (`sod reload ModSettings`).</summary>
public static class HotReload
{
    public static string Run() => ModsTab.Install(Chainloader.PluginInfos[Plugin.Guid].Instance.Config);
}

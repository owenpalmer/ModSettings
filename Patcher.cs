using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using Mono.Cecil;

namespace SoDMods.ModSwitch;

/// <summary>
/// BepInEx preloader patcher that turns plugins on/off before the Chainloader looks at them: every launch it
/// renames Foo.dll -> Foo.dll.disabled for the plugins listed in config/sodmods.modswitch.json, and back for
/// the rest. The in-game Mods tab (ModSettings) only writes that file. BepInEx 5 can't unload a plugin and a
/// loaded DLL is locked, so this is the earliest point a switch can take effect: the preloader runs
/// patchers' Initialize before the Chainloader (injected into UnityEngine.CoreModule) scans BepInEx/plugins.
/// </summary>
public static class Patcher
{
    private static readonly ManualLogSource Log = Logger.CreateLogSource("ModSwitch");

    /// <summary>Required for BepInEx to recognize a patcher; we patch no assemblies.</summary>
    public static IEnumerable<string> TargetDLLs { get; } = new string[0];

    public static void Patch(AssemblyDefinition assembly) { }

    public static void Initialize()
    {
        try
        {
            Apply();
        }
        catch (Exception e)
        {
            Log.LogError($"Left all plugins as they are: {e.Message}");
        }
    }

    private static void Apply()
    {
        List<SwitchState.Entry> state = SwitchState.Load();
        if (state == null)
        {
            Log.LogInfo($"No {SwitchState.FileName}; plugins left as they are");
            return;
        }
        var off = new HashSet<string>(state.Select(e => e.Guid));
        int changed = 0, disabled = 0;
        foreach (string file in SwitchState.PluginFiles().ToList())
        {
            string rel = SwitchState.RelativePath(file);
            try
            {
                List<SwitchState.PluginMeta> plugins = SwitchState.ReadPlugins(file);
                if (plugins.Count == 0)
                    continue; // a library or native DLL: never ours to switch
                // One file can hold several plugins; it's off if any of them is.
                bool wantOff = plugins.Any(p => off.Contains(p.Guid)) && !plugins.Any(p => SwitchState.Protected.Contains(p.Guid));
                bool isOff = SwitchState.IsDisabledFile(file);
                if (wantOff == isOff)
                {
                    if (isOff)
                        disabled++;
                    continue;
                }
                string target = wantOff ? file + SwitchState.DisabledSuffix : SwitchState.EnabledName(file);
                string names = string.Join(", ", plugins.Select(p => p.Name).ToArray());
                if (File.Exists(target))
                {
                    Log.LogWarning($"Can't turn {(wantOff ? "off" : "on")} {names}: {Path.GetFileName(target)} already exists next to {rel}. Remove the stale copy.");
                    continue;
                }
                File.Move(file, target);
                Log.LogMessage($"Turned {(wantOff ? "off" : "on")} {names} ({rel})");
                changed++;
                if (wantOff)
                    disabled++;
            }
            catch (Exception e)
            {
                Log.LogError($"Left {rel} as it is: {e.Message}");
            }
        }
        Log.LogInfo($"{disabled} plugin file(s) off, {changed} changed this launch");
    }
}

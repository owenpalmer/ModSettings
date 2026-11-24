using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using SoDMods.ModSwitch;
using UnityEngine;

namespace SoDMods.ModSettings;

/// <summary>
/// Plugin on/off switches for the Mods list. BepInEx can't unload a plugin, so a switch only takes effect at the
/// next launch: the ModSwitch preloader patcher renames Foo.dll &lt;-&gt; Foo.dll.disabled before the Chainloader
/// runs. Here we list every plugin file (loaded, switched off, or not loaded) and write ModSwitch's switch file.
/// </summary>
internal static class Switches
{
    internal sealed class Mod
    {
        public string Guid, Name, Version, File;
        public PluginInfo Info;                 // set when the Chainloader loaded it
        public List<string> HardDependencies;
        public bool IsOff;                      // its file is *.dll.disabled this session
        public bool SavedOff;                   // what the switch file says for the next launch
        public bool WantOff;                    // the checkbox (staged until Apply saves it)
        public bool Loaded => Info?.Instance != null;
        public bool Pending => WantOff != IsOff;    // differs from what's running
        public bool Unsaved => WantOff != SavedOff;
        public string Key => SwitchState.EnabledName(Path.GetFullPath(File)); // the patcher switches per file
    }

    // Metadata read from files the Chainloader didn't load, by path and write time.
    private static readonly Dictionary<string, (DateTime time, List<SwitchState.PluginMeta> plugins)> metaCache = new();

    /// <summary>Whether the ModSwitch patcher is installed, i.e. switches will be applied at the next launch.</summary>
    public static bool PatcherInstalled =>
        AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "ModSwitch") ||
        (Directory.Exists(Paths.PatcherPluginPath) && Directory.GetFiles(Paths.PatcherPluginPath, "ModSwitch.dll", SearchOption.AllDirectories).Length > 0);

    /// <summary>play.sh relaunches the game when it quits leaving this file (SOD_RELAUNCH_FILE, a name in the game
    /// folder). Not an exit code: the modded client usually crashes in Unity's teardown, which replaces it.</summary>
    private static string RelaunchFile =>
        Environment.GetEnvironmentVariable("SOD_RELAUNCH_FILE") is { Length: > 0 } name ? Path.Combine(Paths.GameRootPath, name) : null;

    public static bool CanRestart => RelaunchFile != null;

    /// <summary>A normal quit (the game's quit handlers still run), after leaving play.sh the relaunch request.</summary>
    public static void Restart()
    {
        File.WriteAllText(RelaunchFile, "Written by ModSettings: play.sh relaunches the game when it finds this file.\n");
        ModsTab.Log.LogMessage("Restarting the game to apply mod switches");
        Application.Quit();
    }

    public static List<Mod> Scan()
    {
        var mods = new List<Mod>();
        foreach (PluginInfo info in Chainloader.PluginInfos.Values)
        {
            mods.Add(new Mod
            {
                Guid = info.Metadata.GUID, Name = info.Metadata.Name, Version = info.Metadata.Version.ToString(), File = info.Location, Info = info,
                HardDependencies = info.Dependencies.Where(d => (d.Flags & BepInDependency.DependencyFlags.HardDependency) != 0)
                                                    .Select(d => d.DependencyGUID).ToList(),
            });
        }
        var loadedFiles = new HashSet<string>(mods.Select(m => Path.GetFullPath(m.File)), StringComparer.OrdinalIgnoreCase);
        foreach (string file in SwitchState.PluginFiles())
        {
            if (loadedFiles.Contains(Path.GetFullPath(file)))
                continue;
            foreach (SwitchState.PluginMeta meta in ReadCached(file))
            {
                if (mods.Any(m => m.Guid == meta.Guid))
                    continue; // e.g. a stale copy next to the loaded one
                mods.Add(new Mod
                {
                    Guid = meta.Guid, Name = meta.Name, Version = meta.Version, File = file,
                    HardDependencies = meta.HardDependencies, IsOff = SwitchState.IsDisabledFile(file),
                });
            }
        }

        HashSet<string> off = null;
        try
        {
            off = SwitchState.Load() is { } state ? new HashSet<string>(state.Select(e => e.Guid)) : null;
        }
        catch (Exception e)
        {
            ModsTab.Log.LogWarning($"Ignoring {SwitchState.FileName} (it will be rewritten on the next switch): {e.Message}");
        }
        foreach (Mod m in mods)
            m.SavedOff = off == null ? m.IsOff : off.Contains(m.Guid) && !SwitchState.Protected.Contains(m.Guid);
        // One file can hold several plugins; the patcher turns the file off if any of them is.
        foreach (var file in mods.GroupBy(m => m.Key, StringComparer.OrdinalIgnoreCase))
            if (file.Any(m => m.SavedOff))
                foreach (Mod m in file)
                    m.SavedOff = true;
        foreach (Mod m in mods)
            m.WantOff = m.SavedOff;
        return mods;
    }

    private static List<SwitchState.PluginMeta> ReadCached(string file)
    {
        DateTime time = File.GetLastWriteTimeUtc(file);
        if (metaCache.TryGetValue(file, out var cached) && cached.time == time)
            return cached.plugins;
        List<SwitchState.PluginMeta> plugins;
        try
        {
            plugins = SwitchState.ReadPlugins(file);
        }
        catch (Exception e)
        {
            ModsTab.Log.LogWarning($"Can't read {SwitchState.RelativePath(file)}: {e.Message}");
            plugins = new List<SwitchState.PluginMeta>();
        }
        metaCache[file] = (time, plugins);
        return plugins;
    }

    /// <summary>Ticks or unticks a mod (and any plugin sharing its file); nothing is saved until <see cref="Save"/>.</summary>
    public static void Stage(List<Mod> mods, Mod mod, bool on)
    {
        foreach (Mod m in mods.Where(m => string.Equals(m.Key, mod.Key, StringComparison.OrdinalIgnoreCase)))
            m.WantOff = !on;
    }

    /// <summary>Writes the ticked state to the switch file, for ModSwitch to apply at the next launch.</summary>
    public static void Save(List<Mod> mods)
    {
        SwitchState.Save(mods.Where(m => m.WantOff).Select(m => new SwitchState.Entry
        {
            Guid = m.Guid, Name = m.Name, Path = SwitchState.RelativePath(m.File),
        }));
        foreach (Mod m in mods)
            m.SavedOff = m.WantOff;
    }

    /// <summary>Mods staying on that need <paramref name="mod"/>, directly or through each other.</summary>
    public static List<Mod> Dependents(List<Mod> mods, Mod mod) =>
        Closure(mod, m => mods.Where(d => !d.WantOff && d.HardDependencies.Contains(m.Guid)));

    /// <summary>Switched-off mods that <paramref name="mod"/> needs, directly or through each other.</summary>
    public static List<Mod> OffDependencies(List<Mod> mods, Mod mod) =>
        Closure(mod, m => m.HardDependencies.Select(g => mods.FirstOrDefault(d => d.Guid == g)).Where(d => d != null && d.WantOff));

    private static List<Mod> Closure(Mod start, Func<Mod, IEnumerable<Mod>> next)
    {
        var found = new List<Mod>();
        var queue = new Queue<Mod>(new[] { start });
        while (queue.Count > 0)
            foreach (Mod m in next(queue.Dequeue()))
                if (m != start && !found.Contains(m))
                {
                    found.Add(m);
                    queue.Enqueue(m);
                }
        return found;
    }

    /// <summary>Why an enabled plugin isn't loaded, as far as we can tell.</summary>
    public static string NotLoadedReason(List<Mod> mods, Mod mod)
    {
        string[] missing = mod.HardDependencies.Where(g => !Chainloader.PluginInfos.TryGetValue(g, out PluginInfo p) || p.Instance == null)
                                               .Select(g => mods.FirstOrDefault(m => m.Guid == g)?.Name ?? g).ToArray();
        return missing.Length > 0 ? "not loaded, needs " + string.Join(", ", missing) : "not loaded";
    }
}

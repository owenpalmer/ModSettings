using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using SoDMods.ModSwitch;

namespace SoDMods.ModSettings;

/// <summary>
/// Plugin on/off switches for the Mods list. BepInEx can't unload a plugin, so a switch normally takes effect at the
/// next launch: the ModSwitch preloader patcher renames Foo.dll &lt;-&gt; Foo.dll.disabled before the Chainloader
/// runs. Here we list every plugin file (loaded, switched off, or not loaded) and write ModSwitch's switch file.
/// A loaded plugin that implements the runtime hooks (<see cref="DisableHookName"/>, <see cref="EnableHookName"/>)
/// is also switched right away; it promises to undo/redo its own effects.
/// </summary>
internal static class Switches
{
    internal sealed class Mod
    {
        public string Guid, Name, Version, File, Description;
        public PluginInfo Info;                 // set when the Chainloader loaded it
        public List<string> HardDependencies;
        public bool IsOff;                      // its file is *.dll.disabled this session
        public bool LiveOff;                    // loaded, but switched off with its runtime hook
        public bool WantOff;                    // the checkbox: what the switch file says for the next launch
        public bool Loaded => Info?.Instance != null;
        public bool Running => Loaded && !LiveOff;
        public bool RunningOff => IsOff || LiveOff;
        public bool Pending => WantOff != RunningOff; // differs from what's running: waits for a restart
        /// <summary>Has both runtime hooks; turning it back on also needs it to have been switched off live.</summary>
        public bool CanSwitchLive => Loaded && Hook(Info.Instance, DisableHookName) != null && Hook(Info.Instance, EnableHookName) != null;
        public bool SwitchesLive => CanSwitchLive && (WantOff || LiveOff);
        public string Key => SwitchState.EnabledName(Path.GetFullPath(File)); // the patcher switches per file
    }

    /// <summary>Optional methods on a plugin class (any visibility, no parameters, found by name so the mod needs no
    /// reference to us): turn everything the mod does off / back on without a restart.</summary>
    public const string DisableHookName = "OnModDisable", EnableHookName = "OnModEnable";

    // Plugins switched off with their hook this session (Mod objects are rebuilt every time the page opens).
    private static readonly HashSet<string> liveOff = new();

    // Metadata read from files the Chainloader didn't load, by path and write time.
    private static readonly Dictionary<string, (DateTime time, List<SwitchState.PluginMeta> plugins)> metaCache = new();

    /// <summary>Whether the ModSwitch patcher is installed, i.e. switches will be applied at the next launch.</summary>
    public static bool PatcherInstalled =>
        AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "ModSwitch") ||
        (Directory.Exists(Paths.PatcherPluginPath) && Directory.GetFiles(Paths.PatcherPluginPath, "ModSwitch.dll", SearchOption.AllDirectories).Length > 0);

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
                    Guid = meta.Guid, Name = meta.Name, Version = meta.Version, File = file, Description = meta.Description,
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
        {
            m.WantOff = off == null ? m.IsOff : off.Contains(m.Guid) && !SwitchState.Protected.Contains(m.Guid);
            m.LiveOff = m.Loaded && liveOff.Contains(m.Guid);
            m.Description = Describe(m);
        }
        // One file can hold several plugins; the patcher turns the file off if any of them is.
        foreach (var file in mods.GroupBy(m => m.Key, StringComparer.OrdinalIgnoreCase))
            if (file.Any(m => m.WantOff))
                foreach (Mod m in file)
                    m.WantOff = true;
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

    /// <summary>Turns mods on or off: saves the switch file (ModSwitch applies it at the next launch) and switches the
    /// ones with runtime hooks right away. Plugins sharing a file switch together. Returns the mods whose hook threw.</summary>
    public static List<Mod> Set(List<Mod> mods, IEnumerable<Mod> changed, bool on)
    {
        foreach (Mod mod in changed.ToList())
            foreach (Mod m in mods.Where(m => string.Equals(m.Key, mod.Key, StringComparison.OrdinalIgnoreCase)))
                m.WantOff = !on;
        SwitchState.Save(mods.Where(m => m.WantOff).Select(m => new SwitchState.Entry
        {
            Guid = m.Guid, Name = m.Name, Path = SwitchState.RelativePath(m.File),
        }));
        return SwitchLive(mods);
    }

    // ------------------------------------------------------------------ descriptions

    // For popular mods that don't describe themselves (BepInEx has no description field).
    private static readonly Dictionary<string, string> KnownDescriptions = new()
    {
        ["com.aidanamite.ConfigTweaks"] = "Helper for other mods: reloads their settings when a config file changes",
        ["com.aidanamite.FirstPerson"] = "First-person camera on foot and while flying",
        ["com.bepis.bepinex.configurationmanager"] = "Press F1 for a window with every mod's settings",
        ["com.sinai.unityexplorer"] = "Press F7 to inspect and edit the running game",
    };

    /// <summary>The mod's own description (a Thunderstore manifest.json next to it, or its [AssemblyDescription]),
    /// else one of <see cref="KnownDescriptions"/>, else null.</summary>
    private static string Describe(Mod m)
    {
        try
        {
            string manifest = Path.Combine(Path.GetDirectoryName(m.File) ?? "", "manifest.json");
            if (File.Exists(manifest) && SwitchState.ParseJson(File.ReadAllText(manifest)) is Dictionary<string, object> o &&
                o.TryGetValue("description", out object d) && d is string text && text.Trim().Length > 0)
                return text.Trim();
        }
        catch (Exception e)
        {
            ModsTab.Log.LogDebug($"{m.Name}: unreadable manifest.json: {e.Message}");
        }
        string own = m.Loaded
            ? (Attribute.GetCustomAttribute(m.Info.Instance.GetType().Assembly, typeof(AssemblyDescriptionAttribute)) as AssemblyDescriptionAttribute)?.Description
            : m.Description;
        if (!string.IsNullOrEmpty(own?.Trim()))
            return own.Trim();
        return KnownDescriptions.TryGetValue(m.Guid, out string known) ? known : null;
    }

    private static MethodInfo Hook(BaseUnityPlugin plugin, string name)
    {
        MethodInfo m = plugin.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        return m != null && m.ReturnType == typeof(void) ? m : null;
    }

    /// <summary>Switches every pending mod that has the runtime hooks, in dependency order: a mod goes off only once
    /// nothing running needs it, and comes back only once everything it needs runs. Returns the mods whose hook threw
    /// (they're left to the next launch, like mods without hooks).</summary>
    public static List<Mod> SwitchLive(List<Mod> mods)
    {
        var failed = new List<Mod>();
        var todo = mods.Where(m => m.Pending && m.SwitchesLive).ToList();
        for (bool progress = true; progress;)
        {
            progress = false;
            foreach (Mod m in todo.ToList())
            {
                bool blocked = m.WantOff
                    ? mods.Any(d => d != m && d.Running && d.HardDependencies.Contains(m.Guid))
                    : m.HardDependencies.Any(g => mods.FirstOrDefault(d => d.Guid == g) is { Running: false });
                if (blocked)
                    continue;
                todo.Remove(m);
                progress = true;
                string hook = m.WantOff ? DisableHookName : EnableHookName;
                try
                {
                    Hook(m.Info.Instance, hook).Invoke(m.Info.Instance, null);
                }
                catch (Exception e)
                {
                    ModsTab.Log.LogError($"{m.Name}: {hook} failed; the switch applies at the next launch.\n{(e as TargetInvocationException)?.InnerException ?? e}");
                    failed.Add(m);
                    continue;
                }
                m.LiveOff = m.WantOff;
                if (m.LiveOff)
                    liveOff.Add(m.Guid);
                else
                    liveOff.Remove(m.Guid);
                ModsTab.Log.LogMessage($"Turned {(m.LiveOff ? "off" : "on")} {m.Name} without a restart");
            }
        }
        return failed;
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

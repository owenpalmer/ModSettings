using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using Mono.Cecil;

namespace SoDMods.ModSwitch;

/// <summary>
/// Shared by the ModSwitch patcher and ModSettings (compiled into both): the switch file that lists the
/// plugins to keep off, and reading plugin metadata from a DLL without loading it.
/// Keep this free of UnityEngine and Chainloader: the patcher runs before UnityEngine.CoreModule is patched
/// and loaded, and touching either from there would load it too early.
/// </summary>
internal static class SwitchState
{
    public const string FileName = "sodmods.modswitch.json";
    /// <summary>A switched-off plugin is renamed Foo.dll -> Foo.dll.disabled (the Chainloader only loads *.dll).</summary>
    public const string DisabledSuffix = ".disabled";
    /// <summary>Never switched off: the Mods tab, so a switch can always be undone in game.</summary>
    public static readonly string[] Protected = { "sodmods.modsettings" };

    public static string StatePath => Path.Combine(Paths.ConfigPath, FileName);

    public sealed class Entry
    {
        public string Guid, Name, Path; // Path: relative to BepInEx/plugins, '/'-separated, without the suffix
    }

    public sealed class PluginMeta
    {
        public string Guid, Name, Version, Description; // Description: the assembly's [AssemblyDescription]
        public readonly List<string> HardDependencies = new();
    }

    // ------------------------------------------------------------------ plugin files

    /// <summary>Every *.dll and *.dll.disabled under BepInEx/plugins.</summary>
    public static IEnumerable<string> PluginFiles() => Directory.Exists(Paths.PluginPath)
        ? Directory.GetFiles(Paths.PluginPath, "*.dll*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || IsDisabledFile(f))
        : Enumerable.Empty<string>();

    public static bool IsDisabledFile(string file) => file.EndsWith(".dll" + DisabledSuffix, StringComparison.OrdinalIgnoreCase);

    public static string EnabledName(string file) => IsDisabledFile(file) ? file.Substring(0, file.Length - DisabledSuffix.Length) : file;

    /// <summary>Path relative to BepInEx/plugins, '/'-separated, as the enabled file's name.</summary>
    public static string RelativePath(string file)
    {
        string full = Path.GetFullPath(EnabledName(file)), root = Path.GetFullPath(Paths.PluginPath);
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            full = full.Substring(root.Length);
        return full.Replace('\\', '/').TrimStart('/');
    }

    // Decoding [BepInDependency(guid, DependencyFlags)] needs the enum's definition, i.e. BepInEx.dll.
    private static readonly DefaultAssemblyResolver Resolver = CreateResolver();

    private static DefaultAssemblyResolver CreateResolver()
    {
        var r = new DefaultAssemblyResolver();
        r.AddSearchDirectory(Paths.BepInExAssemblyDirectory);
        return r;
    }

    /// <summary>The [BepInPlugin] types in a DLL (none for libraries and native DLLs), read with Cecil from a
    /// copy in memory so no handle stays open on the file.</summary>
    public static List<PluginMeta> ReadPlugins(string file)
    {
        var result = new List<PluginMeta>();
        AssemblyDefinition assembly;
        try
        {
            assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(file)), new ReaderParameters { AssemblyResolver = Resolver });
        }
        catch (BadImageFormatException)
        {
            return result;
        }
        using (assembly)
        {
            string description = assembly.CustomAttributes
                .FirstOrDefault(a => a.AttributeType.FullName == "System.Reflection.AssemblyDescriptionAttribute")?
                .ConstructorArguments.FirstOrDefault().Value as string;
            foreach (TypeDefinition type in assembly.MainModule.Types)
            {
                CustomAttribute plugin = type.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "BepInEx.BepInPlugin");
                if (plugin == null || plugin.ConstructorArguments.Count < 3)
                    continue;
                var meta = new PluginMeta
                {
                    Guid = plugin.ConstructorArguments[0].Value as string,
                    Name = plugin.ConstructorArguments[1].Value as string,
                    Version = plugin.ConstructorArguments[2].Value as string,
                    Description = description,
                };
                if (string.IsNullOrEmpty(meta.Guid))
                    continue;
                foreach (CustomAttribute dep in type.CustomAttributes.Where(a => a.AttributeType.FullName == "BepInEx.BepInDependency"))
                {
                    var args = dep.ConstructorArguments;
                    // (guid), (guid, DependencyFlags) or (guid, minimumVersion); HardDependency = 1 is the default.
                    bool hard = args.Count < 2 || args[1].Value is string || (Convert.ToInt32(args[1].Value) & 1) != 0;
                    if (hard && args.Count > 0 && args[0].Value is string guid)
                        meta.HardDependencies.Add(guid);
                }
                result.Add(meta);
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ the switch file

    /// <summary>The plugins to keep off, or null when there's no switch file (then nothing is managed:
    /// files are left as they are, including ones renamed by hand).</summary>
    public static List<Entry> Load()
    {
        if (!File.Exists(StatePath))
            return null;
        var root = new Json(File.ReadAllText(StatePath)).Parse() as Dictionary<string, object>
                   ?? throw new FormatException("expected a JSON object");
        var list = new List<Entry>();
        if (root.TryGetValue("disabled", out object disabled) && disabled is List<object> items)
        {
            foreach (object item in items)
            {
                if (item is string guid) // hand-written: just the GUID
                    list.Add(new Entry { Guid = guid });
                else if (item is Dictionary<string, object> o && o.TryGetValue("guid", out object g) && g is string)
                    list.Add(new Entry { Guid = (string)g, Name = o.TryGetValue("name", out object n) ? n as string : null,
                                         Path = o.TryGetValue("path", out object p) ? p as string : null });
            }
        }
        return list;
    }

    public static void Save(IEnumerable<Entry> disabled)
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"_comment\": \"Plugins ModSwitch keeps off (Foo.dll renamed to Foo.dll.disabled at launch). Written by the in-game Mods tab; delete this file to stop managing plugins.\",\n");
        sb.Append("  \"disabled\": [");
        string sep = "\n";
        foreach (Entry e in disabled)
        {
            sb.Append(sep).Append("    { \"guid\": ").Append(Quote(e.Guid))
              .Append(", \"name\": ").Append(Quote(e.Name)).Append(", \"path\": ").Append(Quote(e.Path)).Append(" }");
            sep = ",\n";
        }
        sb.Append(sep == "\n" ? "]\n}\n" : "\n  ]\n}\n");
        Directory.CreateDirectory(Paths.ConfigPath);
        string tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, sb.ToString());
        if (File.Exists(StatePath))
            File.Delete(StatePath);
        File.Move(tmp, StatePath);
    }

    private static string Quote(string s)
    {
        if (s == null)
            return "null";
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            if (c == '"' || c == '\\')
                sb.Append('\\').Append(c);
            else if (c < ' ')
                sb.Append("\\u").Append(((int)c).ToString("x4"));
            else
                sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    /// <summary>Parses JSON into Dictionary&lt;string, object&gt; / List&lt;object&gt; / string / double / bool / null.</summary>
    public static object ParseJson(string text) => new Json(text).Parse();

    /// <summary>Minimal JSON reader (objects, arrays, strings, numbers, true/false/null): no JSON library
    /// is safe to load this early.</summary>
    private sealed class Json
    {
        private readonly string s;
        private int i;

        public Json(string text) => s = text;

        public object Parse()
        {
            object v = Value();
            Skip();
            if (i < s.Length)
                throw Error("trailing text");
            return v;
        }

        private object Value()
        {
            Skip();
            if (i >= s.Length)
                throw Error("unexpected end");
            switch (s[i])
            {
                case '{':
                    var o = new Dictionary<string, object>();
                    i++;
                    if (Peek('}'))
                        return o;
                    do
                    {
                        Skip();
                        string key = String();
                        Expect(':');
                        o[key] = Value();
                    } while (Peek(','));
                    Expect('}');
                    return o;
                case '[':
                    var a = new List<object>();
                    i++;
                    if (Peek(']'))
                        return a;
                    do
                        a.Add(Value());
                    while (Peek(','));
                    Expect(']');
                    return a;
                case '"':
                    return String();
            }
            foreach (var (word, value) in new (string, object)[] { ("true", true), ("false", false), ("null", null) })
                if (string.CompareOrdinal(s, i, word, 0, word.Length) == 0)
                {
                    i += word.Length;
                    return value;
                }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
                i++;
            if (i > start && double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                return d;
            throw Error("unexpected character");
        }

        private string String()
        {
            if (i >= s.Length || s[i] != '"')
                throw Error("expected a string");
            var sb = new StringBuilder();
            for (i++; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"')
                {
                    i++;
                    return sb.ToString();
                }
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (++i >= s.Length)
                    break;
                char e = s[i];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u' when i + 4 < s.Length:
                        sb.Append((char)int.Parse(s.Substring(i + 1, 4), NumberStyles.HexNumber));
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
            throw Error("unterminated string");
        }

        private void Skip()
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
                i++;
        }

        private bool Peek(char c)
        {
            Skip();
            if (i < s.Length && s[i] == c)
            {
                i++;
                return true;
            }
            return false;
        }

        private void Expect(char c)
        {
            if (!Peek(c))
                throw Error($"expected '{c}'");
        }

        private FormatException Error(string what) => new($"{FileName}: {what} at offset {i}");
    }
}

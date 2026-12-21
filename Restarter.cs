using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// Restarts the game. It allows one copy of itself at a time and needs several seconds to start, so SoDRestart.exe
/// (Restart/restart.c, embedded in this DLL) does it, with a small window in the middle of the screen meanwhile:
///   1. when the Restart button appears, the game draws a "Restarting the game" picture, unseen, and starts SoDRestart,
///      which waits without a window (Prepare); it closes by itself if the game closes without a restart;
///   2. on the click, SoDRestart opens its window with that picture and tells us it's up;
///   3. the game hides its window at once and quits normally behind the scenes, so its own quit handlers run;
///      SoDRestart starts it again with the same command line;
///   4. SoDRestart leaves shortly after the new game's window is there.
/// The game only hides and quits after step 2, so if anything goes wrong before that, it just carries on.
/// </summary>
internal static class Restarter
{
    private const string Prefix = "SODRESTART_", Resource = "SoDRestart.exe";
    private static readonly string Folder = Path.Combine(Paths.CachePath, "ModSettings");
    private static readonly string Picture = Path.Combine(Folder, "message.bmp"), HelperLog = Path.Combine(Folder, "restart.log");
    private static Task<Helper> waiting;
    private static bool busy;

    /// <summary>SoDRestart, waiting for the click.</summary>
    private sealed class Helper
    {
        public IntPtr Process, Go, Up; // we set the event Go on the click; it sets Up once its window is there
        public int Id;
    }

    /// <summary>The slow parts (about half a second), done before the click so that the click itself takes effect at once.</summary>
    public static void Prepare()
    {
        if (waiting != null)
            return;
        Directory.CreateDirectory(Folder);
        string dots = DrawPicture("Restarting the game", Picture);
        // In the background, so the game doesn't hitch. (Plain "Task" is a mission in this game.)
        waiting = System.Threading.Tasks.Task.Run(() => StartHelper(dots));
    }

    public static void Restart()
    {
        if (busy)
            return;
        busy = true;
        ModsTab.Log.LogMessage("Restarting the game");
        try
        {
            Prepare();
            Show(waiting.GetAwaiter().GetResult());
        }
        catch (Exception e)
        {
            waiting = null; // the next click starts another one
            busy = false;
            ModsTab.Log.LogError("Not restarting: " + e);
            Dialog.Tell("The game couldn't restart itself. Close it and start it again to apply your changes.");
            return;
        }
        ShowWindow(GameWindow(), 0); // hidden: quitting takes another second or two
        AudioListener.pause = true;
        Application.quitting += End;
        Application.Quit();
    }

    /// <summary>Has SoDRestart open its window, and waits until it's up. The game stands still meanwhile, which is the
    /// point: nothing changes on screen between the click and that window.</summary>
    private static void Show(Helper helper)
    {
        AllowSetForegroundWindow(helper.Id);
        SetEvent(helper.Go);
        uint first = WaitForMultipleObjects(2, new[] { helper.Up, helper.Process }, false, 10000);
        if (first == 0)
            return;
        TerminateProcess(helper.Process, 1);
        throw new InvalidOperationException((first == 1 ? "SoDRestart.exe stopped" : "SoDRestart.exe showed nothing within 10 seconds") + "; see " + HelperLog);
    }

    private static Helper StartHelper(string dots)
    {
        string id = GetCurrentProcessId().ToString(), name = "SoDRestart-" + Guid.NewGuid().ToString("N");
        var helper = new Helper
        {
            Go = CreateEvent(IntPtr.Zero, true, false, name + "-go"),
            Up = CreateEvent(IntPtr.Zero, true, false, name + "-up"),
        };
        void Pass(string key, string value) => Environment.SetEnvironmentVariable(Prefix + key, value); // it gets a copy of ours
        Pass("PID", id);
        Pass("EXE", Process.GetCurrentProcess().MainModule.FileName);
        Pass("CMDLINE", Marshal.PtrToStringUni(GetCommandLine())); // as it was typed: quoting and all
        Pass("DIR", Directory.GetCurrentDirectory());
        Pass("IMAGE", Picture);
        Pass("DOTS", dots);
        Pass("GO", name + "-go");
        Pass("UP", name + "-up");
        Pass("LOG", HelperLog);
        ProcessInformation started = Start(Extract());
        helper.Process = started.Process;
        helper.Id = started.ProcessId;
        return helper;
    }

    private static IntPtr GameWindow()
    {
        for (IntPtr window = IntPtr.Zero; (window = FindWindowEx(IntPtr.Zero, window, "UnityWndClass", null)) != IntPtr.Zero;)
        {
            GetWindowThreadProcessId(window, out int process);
            if (process == GetCurrentProcessId())
                return window;
        }
        return IntPtr.Zero;
    }

    /// <summary>The game's quit handlers have run (OnApplicationQuit: it leaves the multiplayer room, saves coins). What's
    /// left is Unity taking itself apart, where the modded game tends to crash (PROTOTYPE.md); the crash box would hold
    /// up the restart until someone closes it. So end here, after a second for requests the handlers sent.</summary>
    private static void End()
    {
        PlayerPrefs.Save(); // Unity's own save comes later than this
        ModsTab.Log.LogInfo("Quit; starting again");
        foreach (DiskLogListener log in BepInEx.Logging.Logger.Listeners.OfType<DiskLogListener>())
            log.LogWriter.Flush();
        System.Threading.Thread.Sleep(1000);
        TerminateProcess(GetCurrentProcess(), 0);
    }

    // ------------------------------------------------------------------ the picture

    /// <summary>Draws a text the way the game's message boxes do, without showing it: copies of the box's label and panel, in
    /// front of a camera of their own, drawn into a texture and gone again within this call. Saves it as a .bmp and returns
    /// where SoDRestart's three moving dots go, under the text: "x y radius" in the picture's pixels from its top left.</summary>
    private static string DrawPicture(string message, string file)
    {
        int width = Math.Max(320, Display.main.systemHeight * 45 / 100); // as wide as SoDRestart shows it on this screen
        int layer = Enumerable.Range(8, 24).Last(l => LayerMask.LayerToName(l) == "");
        var root = new GameObject("ModSettings restart picture") { layer = layer };
        RenderTexture target = null, before = RenderTexture.active;
        Texture2D picture = null;
        try
        {
            root.transform.position = new Vector3(0, 0, -5000);
            var panel = root.AddComponent<UIPanel>();
            var box = (GameObject)RsResourceManager.LoadAssetFromResources(Dialog.Prefab);
            UIWidget back = Copy(box.GetComponentsInChildren<UIWidget>(true).First(w => w.name == "TextBkg"), root);
            var text = (UILabel)Copy(box.GetComponentsInChildren<UILabel>(true).First(l => l.transform.parent.name == "TxtDialog"), root);
            text.textID = 0;
            text.text = message;
            foreach (UIRect part in new UIRect[] { panel, back, text })
                part.SendMessage("Start"); // Unity would do it next frame
            float line = text.printedSize.y, w = back.width - line * 2 / 3 /* its border and round corners */, h = 5.6f * line;
            float textAt = 2.2f * line, dotsAt = textAt + 1.6f * line; // from the top
            text.transform.localPosition = new Vector3(0, h / 2 - textAt);
            panel.Refresh();

            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            camera.orthographic = true;
            camera.nearClipPlane = -100;
            camera.farClipPlane = 100;
            camera.cullingMask = 1 << layer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.orthographicSize = h / 2;
            int height = Mathf.RoundToInt(width * h / w);
            target = RenderTexture.GetTemporary(width, height, 24);
            camera.targetTexture = target;
            camera.aspect = w / h;
            camera.Render();
            camera.targetTexture = null;

            RenderTexture.active = target;
            picture = new Texture2D(width, height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            SaveBitmap(file, picture.GetPixels(), width, height);
            float scale = width / w;
            return FormattableString.Invariant($"{width / 2f:0.0} {dotsAt * scale:0.0} {line * scale * 0.17f:0.0}");
        }
        finally
        {
            RenderTexture.active = before;
            if (target != null)
                RenderTexture.ReleaseTemporary(target);
            Object.Destroy(picture);
            Object.DestroyImmediate(root);
        }
    }

    private static UIWidget Copy(UIWidget widget, GameObject parent)
    {
        UIWidget copy = Object.Instantiate(widget, parent.transform);
        copy.gameObject.layer = parent.layer;
        copy.gameObject.SetActive(true);
        copy.enabled = true;
        copy.pivot = UIWidget.Pivot.Center;
        copy.transform.localPosition = Vector3.zero;
        copy.transform.localScale = Vector3.one;
        return copy;
    }

    /// <summary>A 24-bit .bmp; its rows go from the bottom up, like Unity's.</summary>
    private static void SaveBitmap(string file, Color[] pixels, int w, int h)
    {
        const int header = 54;
        int stride = (w * 3 + 3) & ~3; // rows are padded to 4 bytes
        var bmp = new byte[header + stride * h];
        void Int(int at, int value) => BitConverter.GetBytes(value).CopyTo(bmp, at);
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        Int(2, bmp.Length);
        Int(10, header);
        Int(14, 40);
        Int(18, w);
        Int(22, h);
        bmp[26] = 1;
        bmp[28] = 24;
        for (int y = 0; y < h; y++)
            for (int x = 0, to = header + y * stride; x < w; x++, to += 3)
            {
                Color32 c = pixels[y * w + x];
                bmp[to] = c.b;
                bmp[to + 1] = c.g;
                bmp[to + 2] = c.r;
            }
        File.WriteAllBytes(file, bmp);
    }

    // ------------------------------------------------------------------ the helper

    /// <summary>Puts SoDRestart.exe in BepInEx/cache/ModSettings (unless it's there already) and returns its path.</summary>
    private static string Extract()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)
                              ?? throw new FileNotFoundException(Resource + " isn't in this build of ModSettings");
        var exe = new byte[stream.Length];
        for (int read = 0; read < exe.Length;)
            read += stream.Read(exe, read, exe.Length - read);
        string file = Path.Combine(Folder, Resource);
        if (!File.Exists(file) || !File.ReadAllBytes(file).SequenceEqual(exe))
            File.WriteAllBytes(file, exe);
        return file;
    }

    /// <summary>Starts a program with a copy of our environment and returns its handles. Not Process.Start: that lets it
    /// inherit our open handles, and a network port one of them holds then stays taken when the new game wants it.</summary>
    private static ProcessInformation Start(string file)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)), Flags = 0x80 /* no busy cursor */ };
        if (!CreateProcess(file, new StringBuilder($"\"{file}\""), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, Paths.GameRootPath, ref startup, out ProcessInformation started))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(started.Thread);
        return started;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo // STARTUPINFOW
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string file, StringBuilder commandLine, IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles,
                                             uint flags, IntPtr environment, string folder, ref StartupInfo startup, out ProcessInformation started);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern int GetCurrentProcessId();

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", EntryPoint = "GetCommandLineW")]
    private static extern IntPtr GetCommandLine();

    [DllImport("kernel32.dll", EntryPoint = "CreateEventW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateEvent(IntPtr security, bool manualReset, bool initialState, string name);

    [DllImport("kernel32.dll")]
    private static extern bool SetEvent(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForMultipleObjects(int count, IntPtr[] handles, bool all, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr window, out int process);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int how);
}

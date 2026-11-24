using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SoDMods.ModSettings;

/// <summary>
/// While the user types into one of our value boxes, or a key capture is running, keyboard input must
/// not also trigger game actions or other mods' hotkeys (the game itself has no "typing" guard).
/// Two layers, both no-ops when inactive:
///   - KAInput named actions (journal, map, movement, ...) read as not pressed
///   - UnityEngine.Input.GetKey/GetKeyDown/GetKeyUp/GetButton* (how other mods poll hotkeys) read as
///     not pressed, except our own reads (<see cref="Bypass"/>) and, while typing, the keys text editing
///     needs. NGUI's UIInput takes characters from Input.inputString and editing keys from GUI events,
///     which aren't affected.
/// </summary>
internal static class InputGuard
{
    /// <summary>Set around our own key reads (key capture).</summary>
    internal static bool Bypass;

    private static int cachedFrame = -1;
    private static bool cachedActive;

    // Allowed while typing (not while capturing): modifiers (UIInput reads them for shortcuts/selection),
    // editing keys, and Escape (closes the window).
    private static readonly HashSet<KeyCode> TypingKeys = new()
    {
        KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftControl, KeyCode.RightControl,
        KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.LeftCommand, KeyCode.RightCommand,
        KeyCode.Backspace, KeyCode.Delete, KeyCode.Return, KeyCode.KeypadEnter,
        KeyCode.LeftArrow, KeyCode.RightArrow, KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.Home, KeyCode.End,
        KeyCode.Escape,
    };

    private static bool Active
    {
        get
        {
            if (Time.frameCount != cachedFrame)
            {
                cachedFrame = Time.frameCount;
                cachedActive = Rows.IsCapturing || Rows.IsTyping();
            }
            return cachedActive;
        }
    }

    public static void Install(Harmony harmony)
    {
        var keyCodePrefix = new HarmonyMethod(typeof(InputGuard), nameof(KeyCodePrefix));
        var blockBool = new HarmonyMethod(typeof(InputGuard), nameof(BlockBool));
        var blockFloat = new HarmonyMethod(typeof(InputGuard), nameof(BlockFloat));
        foreach (string name in new[] { "GetKey", "GetKeyDown", "GetKeyUp" })
        {
            harmony.Patch(AccessTools.Method(typeof(Input), name, new[] { typeof(KeyCode) }), prefix: keyCodePrefix);
            harmony.Patch(AccessTools.Method(typeof(Input), name, new[] { typeof(string) }), prefix: blockBool);
        }
        foreach (string name in new[] { "GetButton", "GetButtonDown", "GetButtonUp" })
            harmony.Patch(AccessTools.Method(typeof(Input), name, new[] { typeof(string) }), prefix: blockBool);
        foreach (string name in new[] { "GetButton", "GetButtonDown", "GetButtonUp", "GetKey", "GetKeyDown", "GetKeyUp" })
            harmony.Patch(AccessTools.Method(typeof(KAInput), name, new[] { typeof(string) }), prefix: blockBool);
        foreach (string name in new[] { "GetAxis", "GetAxisRaw" })
            harmony.Patch(AccessTools.Method(typeof(KAInput), name, new[] { typeof(string) }), prefix: blockFloat);
    }

    private static bool KeyCodePrefix(KeyCode key, ref bool __result)
    {
        if (Bypass || !Active || (!Rows.IsCapturing && TypingKeys.Contains(key)))
            return true;
        __result = false;
        return false;
    }

    private static bool BlockBool(ref bool __result)
    {
        if (Bypass || !Active)
            return true;
        __result = false;
        return false;
    }

    private static bool BlockFloat(ref float __result)
    {
        if (Bypass || !Active)
            return true;
        __result = 0f;
        return false;
    }
}

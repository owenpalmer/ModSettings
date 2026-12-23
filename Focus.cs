using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SoDMods.ModSettings;

/// <summary>
/// While a setting is being changed, everything but its row goes: the other settings, the X, the eye, the scrollbar, both
/// windows' backgrounds and the dimming, so the change shows on the game behind. A slider brings it all back when the mouse
/// button comes up; a toggle (or stepper) once the mouse leaves it, so it can be clicked on and off meanwhile.
/// Hidden widgets are only disabled: they keep their places, and NGUI ignores the colliders of disabled widgets.
/// </summary>
internal static class Focus
{
    private static readonly List<UIWidget> hidden = new();
    private static KAWidget row;
    private static UiHotkeys popup;
    private static string mod;

    /// <summary>Shows only <paramref name="focused"/> for as long as <paramref name="keep"/> says so (checked every frame from
    /// the next one).</summary>
    public static void Begin(KAWidget focused, string modGuid, Func<bool> keep)
    {
        if (row == focused)
            return; // a toggle clicked again while it's showing alone
        End();
        popup = focused.GetComponentInParent<UiHotkeys>();
        UiOptions ui = popup != null ? popup.GetComponentInParent<UiOptions>(true) : null;
        if (ui == null)
            return;
        row = focused;
        mod = modGuid;
        // First: taking input focus again makes the game show every widget of the popup's list.
        KAUI.RemoveExclusive(popup);
        KAUI.SetExclusive(popup, SeeThrough.ClearMask);
        SeeThrough.Hide(ui, null, true);
        foreach (UIWidget w in popup.GetComponentsInChildren<UIWidget>(true))
            if (w.enabled && !w.transform.IsChildOf(focused.transform))
            {
                w.enabled = false;
                hidden.Add(w);
            }
        popup.StartCoroutine(Watch(focused, keep));
    }

    /// <summary>Brings everything back, as the eye last left it.</summary>
    public static void End()
    {
        if (row == null)
            return;
        foreach (UIWidget w in hidden)
            if (w != null)
                w.enabled = true;
        hidden.Clear();
        row = null;
        if (popup != null && popup.gameObject.activeInHierarchy && popup.GetComponentInParent<UiOptions>(true) is { } ui)
            SeeThrough.Apply(ui, popup, mod);
        popup = null;
    }

    private static IEnumerator Watch(KAWidget focused, Func<bool> keep)
    {
        yield return null; // the frame of the press itself
        while (row == focused && focused != null && focused.gameObject.activeInHierarchy && ModsTab.Try(keep))
            yield return null;
        if (row == focused)
            End();
    }

    /// <summary>For sliders: while the mouse button (or a finger) is down.</summary>
    public static bool Pressed() => Input.GetMouseButton(0) || Input.touchCount > 0;

    /// <summary>For buttons: while the mouse is over the row's control.</summary>
    public static Func<bool> Hovering(KAWidget w) => () =>
        UICamera.hoveredObject != null && UICamera.hoveredObject.transform.IsChildOf(w.transform);
}

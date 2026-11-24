using System;
using UnityEngine;

namespace SoDMods.ModSettings;

/// <summary>A Yes/No question in the game's generic dialog (the one the MMO toggle uses). The dialog reports
/// the answer with SendMessage, so each question gets a small receiver object.</summary>
internal class Dialog : MonoBehaviour
{
    private Action yes, no;

    public static void Ask(string text, Action yes, Action no = null)
    {
        var go = new GameObject("ModSettingsDialog");
        var dialog = go.AddComponent<Dialog>();
        dialog.yes = yes;
        dialog.no = no;
        if (GameUtilities.DisplayGenericDB("PfKAUIGenericDB", text, "Mods", go, nameof(OnYes), nameof(OnNo), null, null, inDestroyOnClick: true) == null)
            Destroy(go);
    }

    private void OnYes() => Answer(yes);

    private void OnNo() => Answer(no);

    private void Answer(Action action)
    {
        Destroy(gameObject);
        if (action != null)
            ModsTab.Guard(action);
    }
}

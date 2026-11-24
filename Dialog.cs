using System;

namespace SoDMods.ModSettings;

/// <summary>A Yes/No question in the game's generic dialog (the one the MMO toggle uses). The answer comes through
/// its OnMessageReceived event, not SendMessage to a receiver object: adding one of our own MonoBehaviours fails
/// after a hot reload (Unity resolves script classes by assembly and class name, and every reload is another
/// "ModSettings" assembly).</summary>
internal static class Dialog
{
    private const string Yes = "Yes", No = "No";

    public static void Ask(string text, Action yes, Action no = null)
    {
        KAUIGenericDB db = GameUtilities.DisplayGenericDB("PfKAUIGenericDB", text, "Mods", null, Yes, No, null, null, inDestroyOnClick: true);
        if (db == null)
            return;
        db.OnMessageReceived += message =>
        {
            Action answer = message == Yes ? yes : message == No ? no : null;
            if (answer != null)
                ModsTab.Guard(answer);
        };
    }
}

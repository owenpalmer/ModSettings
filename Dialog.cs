using System;

namespace SoDMods.ModSettings;

/// <summary>Messages and Yes/No questions in the game's generic dialog (the one the MMO toggle uses). The answer comes through
/// its OnMessageReceived event, not SendMessage to a receiver object: adding one of our own MonoBehaviours fails
/// after a hot reload (Unity resolves script classes by assembly and class name, and every reload is another
/// "ModSettings" assembly).</summary>
internal static class Dialog
{
    internal const string Prefab = "PfKAUIGenericDB";
    private const string Title = "Mods", Yes = "Yes", No = "No", Ok = "OK";

    public static void Ask(string text, Action yes, Action no = null)
    {
        KAUIGenericDB db = GameUtilities.DisplayGenericDB(Prefab, text, Title, null, Yes, No, null, null, inDestroyOnClick: true);
        if (db == null)
            return;
        db.OnMessageReceived += message =>
        {
            Action answer = message == Yes ? yes : message == No ? no : null;
            if (answer != null)
                ModsTab.Guard(answer);
        };
    }

    /// <summary>A message with an OK button.</summary>
    public static void Tell(string text) =>
        GameUtilities.DisplayGenericDB(Prefab, text, Title, null, null, null, Ok, null, inDestroyOnClick: true);
}

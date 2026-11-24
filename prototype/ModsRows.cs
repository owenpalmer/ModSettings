// Live-prototype row registry (sent via `sod eval`; compiled as ModRow / ModsRows2 in the REPL session).
public class ModRow { public BepInEx.Configuration.ConfigEntryBase Entry; public string Plugin; }
public static class ModsRows2
{
    public static UiSettingsMenu Menu;
    public static readonly Dictionary<KAWidget, ModRow> Rows = new Dictionary<KAWidget, ModRow>();
    public static string Label(ModRow r)
    {
        object v = r.Entry.BoxedValue;
        return r.Plugin + ": " + r.Entry.Definition.Key + "   " + (v is bool b ? (b ? "ON" : "OFF") : v.ToString());
    }
    // KAUIMenu.OnClick postfix (patched with Harmony id "devbridge.modsrows"): only our rows in our menu.
    public static void OnClickPostfix(KAUIMenu __instance, KAWidget inWidget)
    {
        if (__instance != Menu || inWidget == null || !Rows.TryGetValue(inWidget, out var row)) return;
        if (row.Entry.BoxedValue is bool b)
        {
            row.Entry.BoxedValue = !b;
            if (inWidget is KAToggleButton t) t.SetChecked(!b);
        }
        inWidget.SetText(Label(row));
    }
}

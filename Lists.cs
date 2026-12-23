using System.Linq;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// Builds scrolling lists out of the game's own pieces: a copy of the Gameplay page's settings menu
/// (UiSettingsMenu : KAUIMenu, a clipped KAUIDraggablePanel with a KAUIMenuGrid) plus a copy of the
/// Graphics settings' KAScrollBar.
/// </summary>
internal static class Lists
{
    internal const float ColumnGap = 32;
    private const float ScrollBarRoom = 28;  // rows sit left of centre by half of this
    private const int ScrollBarInset = 26;   // track inset from the list's top/bottom (arrows go there)

    /// <summary>Creates an empty scrolling list under <paramref name="parent"/>. It fills up row by row; whoever fills it calls
    /// <see cref="SetRows"/> first.</summary>
    /// <param name="center">The Settings window's Anchor-Center (templates live under it).</param>
    /// <param name="size">Visible list area (clip region) in UI units.</param>
    /// <param name="panelDepth">Must sort above whatever window the list sits in.</param>
    public static UiSettingsMenu Create(Transform center, Transform parent, string name, Vector3 localPosition, Vector2 size, int panelDepth,
                                        int columns = 1)
    {
        Transform template = center.Find("TabPageGameplay/UiSettingMenu");
        GameObject root = InstantiateInactive(template.gameObject, parent);
        root.name = name;
        root.transform.localPosition = localPosition;

        Transform list = root.transform.Find("KAUIMenu");
        list.localPosition = Vector3.zero;
        var menu = list.GetComponent<UiSettingsMenu>();
        menu._SettingOptions = new UiSettingsMenu.SettingOption[0];
        menu._AllowDrag = false; // UIDragScrollView forwards drags instead (no double-drag)
        var panel = list.GetComponent<UIPanel>();
        panel.depth = panelDepth;
        panel.baseClipRegion = new Vector4(0, 0, size.x, size.y);
        panel.clipOffset = Vector2.zero;

        KAUIMenuGrid grid = list.GetComponentInChildren<KAUIMenuGrid>(true);
        foreach (Transform c in grid.transform.Cast<Transform>().ToList())
            Object.DestroyImmediate(c.gameObject); // copied buttons; nothing has started yet
        grid.maxPerLine = columns;
        grid.cellWidth = columns == 1 ? size.x : RowWidth(menu) + ColumnGap;
        grid.transform.localPosition = new Vector3(-ScrollBarRoom / 2 - (columns - 1) * grid.cellWidth / 2, 0, 0);

        var scroll = list.GetComponent<KAUIDraggablePanel>();
        scroll.scrollWheelFactor = 800f; // this NGUI scales wheel input by the UI root's tiny world scale; 800 ~ one row per notch
        AddDragArea(root.transform, list, scroll);
        AddScrollBar(center, root.transform, list, scroll, panelDepth + 1);
        FitParts(menu);
        root.SetActive(true);
        return menu;
    }

    /// <summary>Changes how much of the list shows, from its top edge down. The rows stay where they are, unless that leaves a
    /// gap under the last one.</summary>
    public static void SetHeight(KAUIMenu menu, float height)
    {
        var panel = menu.GetComponent<UIPanel>();
        Vector4 clip = panel.baseClipRegion;
        if (clip.w == height)
            return;
        // The scroll view reacts by keeping its scrollbar's value, which moves the rows; put them back.
        Vector3 position = menu.transform.localPosition;
        Vector2 offset = panel.clipOffset;
        panel.baseClipRegion = new Vector4(clip.x, clip.y + (clip.w - height) / 2, clip.z, height);
        menu.transform.localPosition = position;
        panel.clipOffset = offset;
        FitParts(menu);
        var scroll = menu.GetComponent<UIScrollView>();
        scroll.RestrictWithinBounds(instant: true);
        scroll.UpdateScrollbars(recalculateBounds: true);
    }

    /// <summary>Scrolls just far enough to show all of a row that the list's bottom edge cuts off.</summary>
    public static void Reveal(KAUIMenu menu, KAWidget row)
    {
        var panel = menu.GetComponent<UIPanel>();
        Vector4 view = panel.finalClipRegion; // where the rows are: they move with the list when it scrolls
        float bottom = menu.transform.InverseTransformPoint(row.transform.position).y - row.GetComponent<BoxCollider>().size.y / 2;
        float hidden = view.y - view.w / 2 + panel.clipSoftness.y - bottom;
        if (hidden > 0)
            menu.GetComponent<UIScrollView>().MoveRelative(new Vector3(0, hidden, 0));
    }

    /// <summary>Sets how high the rows are and how far apart.</summary>
    public static void SetRows(UiSettingsMenu menu, float height, float gap)
    {
        KAUIMenuGrid grid = menu.GetComponentInChildren<KAUIMenuGrid>(true);
        grid.cellHeight = height + gap;
        Vector3 first = grid.transform.localPosition; // the first row's middle
        Vector4 clip = menu.GetComponent<UIPanel>().baseClipRegion;
        first.y = clip.y + clip.w / 2 - height / 2 - 10;
        grid.transform.localPosition = first;
    }

    /// <summary>Width rows should be so their columns fit beside the scrollbar.</summary>
    public static int RowWidth(UiSettingsMenu menu) => RowWidth(menu.GetComponent<UIPanel>().baseClipRegion.z, Columns(menu));

    /// <summary>Width of the rows in a list <paramref name="listWidth"/> wide with that many columns.</summary>
    public static int RowWidth(float listWidth, int columns) => (int)((listWidth - ScrollBarRoom - 20 - (columns - 1) * ColumnGap) / columns);

    public static int Columns(KAUIMenu menu) => menu.GetComponentInChildren<KAUIMenuGrid>(true).maxPerLine;

    /// <summary>A copied widget may be wearing its disabled tint (grey). Enabling restores UIWidget.pOrgColorTint, which
    /// isn't serialized, so the copy would keep the grey as its "real" colour; carry the template's real colours over.</summary>
    public static void CopyRealColors(Transform template, Transform copy)
    {
        UIWidget[] from = template.GetComponentsInChildren<UIWidget>(true), to = copy.GetComponentsInChildren<UIWidget>(true);
        for (int i = 0; i < from.Length && i < to.Length; i++)
        {
            Color c = from[i].pOrgColorTint.a > 0 ? from[i].pOrgColorTint : from[i].color;
            to[i].color = c;
            to[i].pOrgColorTint = c;
        }
    }

    /// <summary>A copy of one of the game's text buttons (a KAWidget with a "Label") saying something else, enabled whatever
    /// the template's state. Its object is inactive.</summary>
    public static GameObject CopyButton(Transform template, Transform parent, string name, string text, Vector3 position, float scale)
    {
        GameObject button = InstantiateInactive(template.gameObject, parent);
        button.name = name;
        CopyRealColors(template, button.transform);
        // The template may be greyed out ("Default" is while the graphics settings are the defaults), and the copy would
        // start out that way too. Its Start applies this state.
        Traverse.Create(button.GetComponent<KAWidget>()).Field("_State").SetValue(KAUIState.INTERACTIVE);
        button.transform.localPosition = position;
        button.transform.localScale = new Vector3(scale, scale, 1);
        UILabel label = button.transform.Find("Label")?.GetComponent<UILabel>();
        if (label != null)
        {
            // As KAWidget.SetText does; otherwise its locale pass restores the template's text (the label caches its
            // previous text as "English" on the first change).
            label.textID = 0;
            label.text = text;
            label.ResetEnglishText();
            label.overflowMethod = UILabel.Overflow.ShrinkContent;
        }
        return button;
    }

    /// <summary>Call for anything added to a widget or window that's already awake. The game counts what uses each sprite
    /// sheet and font, and unloads one when nothing does. Widgets count their parts when they wake up and take back
    /// whatever they have when destroyed, so with uncounted parts the game's own windows end up without pictures.</summary>
    public static void Count(GameObject part) => KAUI.UpdateReferences(part, add: true);

    /// <summary>Destroys something that <see cref="Count"/> was called for and that no widget owns.</summary>
    public static void Remove(GameObject part)
    {
        KAUI.UpdateReferences(part, add: false);
        Object.DestroyImmediate(part);
    }

    /// <summary>Instantiates under an inactive holder so none of the copy's scripts Awake/Start until we're done editing it.</summary>
    public static GameObject InstantiateInactive(GameObject template, Transform parent)
    {
        var holder = new GameObject("_building");
        holder.SetActive(false);
        holder.transform.SetParent(parent, false);
        GameObject copy = Object.Instantiate(template, holder.transform);
        copy.SetActive(false);
        copy.transform.SetParent(parent, false);
        Object.DestroyImmediate(holder);
        return copy;
    }

    /// <summary>Invisible drag/wheel catcher behind the rows. It stays outside the moving list, and its
    /// panel (the parent window's) sorts below the list's panel, so rows still win clicks.</summary>
    private static void AddDragArea(Transform root, Transform list, UIScrollView scroll)
    {
        var area = new GameObject("DragArea") { layer = list.gameObject.layer };
        area.transform.SetParent(root, false);
        area.AddComponent<UIWidget>().depth = -10;
        area.AddComponent<BoxCollider>();
        area.AddComponent<UIDragScrollView>().scrollView = scroll;
    }

    /// <summary>Fits the drag area and the scrollbar to the part of the list that shows.</summary>
    private static void FitParts(KAUIMenu menu)
    {
        Vector4 clip = menu.GetComponent<UIPanel>().baseClipRegion;
        Transform root = menu.transform.parent, area = root.Find("DragArea"), bar = root.Find("ScrollBarPanel/VScrollBar");
        area.localPosition = new Vector3(clip.x, clip.y, 0);
        area.GetComponent<UIWidget>().SetDimensions((int)clip.z, (int)clip.w);
        area.GetComponent<BoxCollider>().size = new Vector3(clip.z, clip.w, 1);
        if (bar == null)
            return;
        int track = (int)clip.w - 2 * ScrollBarInset;
        bar.localPosition = new Vector3(clip.x + clip.z / 2 - 16, clip.y + clip.w / 2 - ScrollBarInset, 0);
        bar.Find("Background").GetComponent<UIWidget>().height = track; // it resizes its collider itself
        bar.Find("Foreground").GetComponent<UIWidget>().height = track;
        bar.Find("ArrowDown").localPosition = new Vector3(0, -track - 14, 0);
    }

    private static void AddScrollBar(Transform center, Transform root, Transform list, KAUIDraggablePanel scroll, int depth)
    {
        Transform template = center.Find("TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate/Options/Panel/VScrollBar");
        if (template == null)
        {
            ModsTab.Log.LogWarning("Scrollbar template not found; lists will scroll without a scrollbar.");
            return;
        }
        var holder = new GameObject("ScrollBarPanel") { layer = list.gameObject.layer };
        holder.transform.SetParent(root, false);
        holder.AddComponent<UIPanel>().depth = depth; // non-clipped, above the list
        Transform bar = Object.Instantiate(template.gameObject, holder.transform).transform;
        bar.name = "VScrollBar";
        bar.gameObject.SetActive(true);
        scroll.verticalScrollBar = bar.GetComponent<UIScrollBar>();
        scroll.showScrollBars = UIScrollView.ShowCondition.Always;
        // KAUIMenu caches its KAScrollBar from verticalScrollBar on Start (may already have run).
        Traverse.Create(list.GetComponent<KAUIMenu>()).Field("mVerticalScrollbar").SetValue(bar.GetComponent<KAScrollBar>());
    }
}

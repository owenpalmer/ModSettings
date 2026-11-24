using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// The Mods page: one card per plugin (loaded, switched off, or not loaded), framed like the Audio/Visual page's
/// panels:
///   [on/off]  [Name  vX  status]
///             [description]          (Configure)
/// A checkbox click takes effect at once: it's saved for the next launch (ModSwitch) and mods with runtime hooks
/// switch right away; the line under the list says which changes wait for a restart.
/// </summary>
internal static class ModCards
{
    public const float CellHeight = 130; // card + gap: the list grid's cell height
    private const float CardHeight = 116, Pad = 24;
    // The frame's gold line sits ~9 units inside its rect; text stays within these insets from the card's edge.
    private const float InsetTop = 16, InsetBottom = 18;
    private static readonly Color DescriptionColor = new(0.71f, 0.69f, 0.63f);
    private static readonly Color WarningColor = new(1f, 0.55f, 0.2f);
    // The name-visibility popup's checkbox sprites.
    private const string CheckOn = "AniDWDragonsBaseTeammateSelectedSelected", CheckOff = "AniDWDragonsBaseTeammateSelectedIdle";

    internal static KAUIMenu Menu;
    private static List<Switches.Mod> mods = new();
    private static readonly Dictionary<Switches.Mod, KAWidget> cards = new();
    private static readonly Dictionary<KAWidget, Switches.Mod> configureButtons = new();
    private static UILabel status;
    private static string liveNote; // e.g. "Game Hotkeys turned off, no restart needed" (mods with runtime hooks)
    private static Color textColor = Color.white;

    public static void Populate(UiSettingsMenu m, Transform center, UILabel statusLabel)
    {
        m.ClearItems();
        cards.Clear();
        configureButtons.Clear();
        liveNote = null;
        Menu = m;
        status = statusLabel;
        Transform gameplay = center.Find("TabPageGameplay");
        KAWidget template = gameplay.Find("BtnSettingsTemplate").GetComponent<KAWidget>();
        textColor = template.transform.Find("Label").GetComponent<UILabel>().color;
        var parts = new Parts
        {
            Frame = center.Find("TabPageAudioVisual/PfUiAudioSettings/Background/Bkg_AudioSlidersPanel"),
            Check = gameplay.Find("PfUINamesVisibilitySettings/BtnYourName/IcoCheckmark"),
            Button = center.Find("TabPageAudioVisual/PfUiGraphicSettings/BtnDefault"),
        };

        mods = Switches.Scan();
        foreach (Switches.Mod mod in mods.Where(x => x.Guid != Plugin.Guid).OrderBy(x => x.Name))
            cards[mod] = AddCard(m, template, parts, mod);
        Refresh();
        Rows.SetArrowStep(m);
    }

    /// <summary>Templates copied into every card.</summary>
    private struct Parts
    {
        public Transform Frame;  // the Audio Settings panel's background (gold frame)
        public Transform Check;  // a checkbox sprite
        public Transform Button; // the Graphics settings' "Default" button
    }

    private static KAWidget AddCard(UiSettingsMenu m, KAWidget template, Parts parts, Switches.Mod mod)
    {
        KAWidget card = Rows.AddButton(m, template, "Mod_" + mod.Guid, mod.Name);
        float w = Lists.RowWidth(m), top = CardHeight / 2, left = -w / 2;
        // The card itself isn't a button: no button look, hover or press effects. Its collider stays, for dragging.
        card.transform.Find("Background")?.gameObject.SetActive(false);
        card._HoverInfo = new KASkinInfo();
        if (card is KAButton button)
        {
            button._PressInfo = new KASkinInfo();
            button._ClickInfo = new KASkinInfo();
        }
        card.GetComponent<BoxCollider>().size = new Vector3(w, CardHeight, 1);

        if (parts.Frame != null)
        {
            UISprite frame = Object.Instantiate(parts.Frame.gameObject, card.transform).GetComponent<UISprite>();
            frame.name = "Frame";
            frame.gameObject.SetActive(true);
            frame.enabled = true; // template widgets are hidden by disabling them
            frame.transform.localPosition = Vector3.zero;
            frame.transform.localScale = Vector3.one;
            frame.width = (int)w;
            frame.height = (int)CardHeight;
            frame.depth = 0;
        }

        // [checkbox] [title / description] [Configure], the controls centred vertically. Both labels hang from their
        // top edge in a fixed box and shrink to fit it, so text never leaves the frame.
        const float titleHeight = 30, gap = 4, checkSpace = 42, buttonHalfWidth = 54;
        const float controlsY = 5; // the frame's visual centre: its bottom edge is thicker than its top
        bool configurable = parts.Button != null && HasSettings(mod);
        float buttonX = w / 2 - 20 - buttonHalfWidth;
        float textLeft = left + Pad + checkSpace, textRight = configurable ? buttonX - buttonHalfWidth - 14 : w / 2 - Pad;
        float textTop = top - InsetTop, textBottom = -top + InsetBottom, descriptionTop = textTop - titleHeight - gap;
        UILabel title = card.transform.Find("Label").GetComponent<UILabel>();
        Place(title, new Vector3(textLeft, textTop, 0), (int)(textRight - textLeft), (int)titleHeight, 24, 1);
        title.supportEncoding = true; // version and status are coloured inline

        UILabel description = Object.Instantiate(title.gameObject, card.transform).GetComponent<UILabel>();
        description.name = "Description";
        Place(description, new Vector3(textLeft, descriptionTop, 0), (int)(textRight - textLeft), (int)(descriptionTop - textBottom), 18, 2);
        description.supportEncoding = false;
        description.color = DescriptionColor;

        if (parts.Check != null)
            AddCheckbox(m, card, parts.Check, mod, new Vector3(left + Pad + 12, controlsY, 0));
        if (configurable)
            AddConfigure(m, card, parts.Button, mod, new Vector3(buttonX, controlsY, 0));
        return card;
    }

    /// <summary>Positions a label by its top-left corner.</summary>
    private static void Place(UILabel label, Vector3 position, int width, int height, int fontSize, int lines)
    {
        label.pivot = UIWidget.Pivot.TopLeft;
        label.alignment = NGUIText.Alignment.Left;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.maxLineCount = lines;
        label.width = width;
        label.height = height;
        label.fontSize = fontSize;
        label.depth = 2;
        label.transform.localPosition = position;
    }

    private static void AddCheckbox(UiSettingsMenu m, KAWidget card, Transform template, Switches.Mod mod, Vector3 position)
    {
        GameObject box = Object.Instantiate(template.gameObject, card.transform);
        box.name = "Switch";
        box.SetActive(true);
        box.transform.localPosition = position;
        box.transform.localScale = Vector3.one;
        UISprite sprite = box.GetComponent<UISprite>();
        sprite.enabled = true;
        sprite.depth = 3;
        box.AddComponent<BoxCollider>().size = new Vector3(70, 60, 1);
        box.AddComponent<UIDragScrollView>().scrollView = m.GetComponent<KAUIDraggablePanel>();
        // Not a KAWidget, so NGUI's click goes straight to this listener (not the card).
        UIEventListener.Get(box).onClick += _ => ModsTab.Guard(() => OnSwitchClicked(mod));
    }

    /// <summary>A small copy of the "Default" button. As a child KAWidget it registers with the card, and its clicks
    /// reach the list's KAUIMenu.OnClick (see <see cref="OnClick"/>).</summary>
    private static void AddConfigure(UiSettingsMenu m, KAWidget card, Transform template, Switches.Mod mod, Vector3 position)
    {
        GameObject button = Lists.InstantiateInactive(template.gameObject, card.transform);
        button.name = "BtnConfigure";
        Lists.CopyRealColors(template, button.transform);
        button.transform.localPosition = position;
        button.transform.localScale = new Vector3(0.62f, 0.62f, 1);
        UILabel label = button.transform.Find("Label")?.GetComponent<UILabel>();
        if (label != null)
        {
            // As KAWidget.SetText does; otherwise its locale pass restores the template's "Default" (the label
            // caches its previous text as "English" on the first change).
            label.textID = 0;
            label.text = "Configure";
            label.ResetEnglishText();
            label.overflowMethod = UILabel.Overflow.ShrinkContent;
        }
        button.AddComponent<UIDragScrollView>().scrollView = m.GetComponent<KAUIDraggablePanel>();
        button.SetActive(true);
        configureButtons[button.GetComponent<KAWidget>()] = mod;
    }

    /// <summary>Loaded mods: any setting editable here. Others aren't loaded, so guess from their config file.</summary>
    private static bool HasSettings(Switches.Mod mod) => mod.Loaded
        ? Rows.EditableEntries(mod.Info).Any()
        : File.Exists(Path.Combine(Paths.ConfigPath, mod.Guid + ".cfg"));

    // ------------------------------------------------------------------ state

    /// <summary>Updates every card (title + status, description, checkbox, Configure) and the status line.</summary>
    private static void Refresh()
    {
        foreach (var pair in cards)
        {
            Switches.Mod mod = pair.Key;
            KAWidget card = pair.Value;
            if (card == null)
                continue;
            List<Switches.Mod> offDeps = mod.WantOff ? new List<Switches.Mod>() : Switches.OffDependencies(mods, mod);
            (string text, string color) state =
                offDeps.Count > 0 ? ("needs " + Names(offDeps), "ff8c33")
                : mod.Pending ? (mod.WantOff ? "off after restart" : "on after restart", "d69d44")
                : mod.RunningOff ? ("off", "999999")
                : !mod.Loaded ? (Switches.NotLoadedReason(mods, mod), "999999")
                : (null, null);
            card.SetText($"{mod.Name}   [a8a294]v{mod.Version}[-]" + (state.text != null ? $"   [{state.color}]{state.text}[-]" : ""));
            Rows.SetLabelColor(card, mod.RunningOff || !mod.Loaded ? Rows.DisabledColor : textColor);

            UILabel description = card.transform.Find("Description")?.GetComponent<UILabel>();
            if (description != null)
                description.text = mod.Description ?? SettingsCount(mod);
            UISprite box = card.transform.Find("Switch")?.GetComponent<UISprite>();
            if (box != null)
                box.spriteName = mod.WantOff ? CheckOff : CheckOn;
            // Faded unless the mod is on (and running): there's nothing live to configure otherwise.
            card.transform.Find("BtnConfigure")?.GetComponent<KAWidget>()?.SetDisabled(!mod.Running || mod.WantOff);
        }
        UpdateStatus();
    }

    private static string SettingsCount(Switches.Mod mod)
    {
        if (!mod.Loaded)
            return "";
        int n = Rows.EditableEntries(mod.Info).Count();
        return n == 0 ? "No settings" : n == 1 ? "1 setting" : $"{n} settings";
    }

    private static void UpdateStatus()
    {
        if (status == null)
            return;
        List<Switches.Mod> waiting = cards.Keys.Where(m => m.Pending).OrderBy(m => m.Name).ToList();
        string live = liveNote != null ? liveNote + ". " : "";
        if (waiting.Count == 0)
        {
            status.text = liveNote ?? "";
            status.color = textColor;
        }
        else if (!Switches.PatcherInstalled)
        {
            status.text = live + "Other changes need the ModSwitch patcher in BepInEx/patchers";
            status.color = WarningColor;
        }
        else
        {
            status.text = live + "Restart required: " + string.Join(", ", waiting.Select(m => $"{m.Name} turns {(m.WantOff ? "off" : "on")}").ToArray());
            status.color = Rows.HeaderColor;
        }
    }

    // ------------------------------------------------------------------ clicks

    /// <summary>KAUIMenu.OnClick on our list (via Rows.OnMenuClickPostfix): only Configure buttons do something.</summary>
    internal static void OnClick(KAWidget widget)
    {
        if (configureButtons.TryGetValue(widget, out Switches.Mod mod) && mod.Running && !mod.WantOff)
            ModsTab.OpenModal(widget.GetComponentInParent<UiOptions>(), mod.Info);
    }

    private static void OnSwitchClicked(Switches.Mod mod)
    {
        if (mod.WantOff)
        {
            List<Switches.Mod> deps = Switches.OffDependencies(mods, mod);
            if (deps.Count > 0)
            {
                Dialog.Ask($"{mod.Name} needs {Names(deps)}, which {(deps.Count == 1 ? "is" : "are")} off.\nTurn {(deps.Count == 1 ? "it" : "them")} on too?",
                           yes: () => Switch(deps.Concat(new[] { mod }), true), no: () => Switch(new[] { mod }, true));
                return;
            }
        }
        else
        {
            List<Switches.Mod> dependents = Switches.Dependents(mods, mod);
            if (dependents.Count > 0)
            {
                Dialog.Ask($"{Names(dependents)} need{(dependents.Count == 1 ? "s" : "")} {mod.Name} and won't load without it.\nTurn {mod.Name} off anyway?",
                           yes: () => Switch(new[] { mod }, false));
                return;
            }
        }
        Switch(new[] { mod }, mod.WantOff);
    }

    private static void Switch(IEnumerable<Switches.Mod> list, bool on)
    {
        Dictionary<Switches.Mod, bool> before = mods.ToDictionary(m => m, m => m.LiveOff);
        Switches.Set(mods, list, on); // a failed hook is logged and simply stays pending
        // Say so when a mod switched without a restart, or the click looks like it did nothing.
        string[] switched = mods.Where(m => m.LiveOff != before[m]).Select(m => $"{m.Name} turned {(m.LiveOff ? "off" : "on")}").ToArray();
        liveNote = switched.Length > 0 ? string.Join(", ", switched) + ", no restart needed" : null;
        if (Menu != null && Menu.gameObject.activeInHierarchy)
            Refresh();
    }

    private static string Names(IEnumerable<Switches.Mod> list) => string.Join(", ", list.Select(m => m.Name).ToArray());
}

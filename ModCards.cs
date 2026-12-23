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
///   [on/off]  [Name  vX  status]     (Configure)
/// or, with the Compact view setting off:
///   [on/off]  [Name  vX  status]
///             [description]          (Configure)
/// Our own card has no on/off: this tab is what turns mods back on.
/// A checkbox click takes effect at once: it's saved for the next launch (ModSwitch) and mods with runtime hooks
/// switch right away; the line under the list says which changes wait for a restart, with a button that does it.
/// </summary>
internal static class ModCards
{
    internal const float ButtonScale = 0.62f, CompactButtonScale = 0.56f; // of the "Default" button, for Configure and Restart
    private const float FullHeight = 116, CompactHeight = 60;
    private const float FullGap = -8, CompactGap = -6; // the frame's art is ~9 smaller than its rect on every side
    private const float CompactArt = 0.6f; // the frame's size: its corners take 56, and would meet in a point on a low card
    private const float Pad = 24;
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
    private static GameObject restartButton;
    private static Color textColor = Color.white;
    private static bool compact; // the view the cards are built for

    /// <summary>Whether the view was changed since the cards were built.</summary>
    public static bool Outdated => compact != Settings.CompactView.Value ||
                                   (Settings.Order.Value == ModOrder.Recent && configured != Settings.LastConfigured.Value);
    private static string configured; // the configuration times the order was built from

    public static void Populate(UiSettingsMenu m, Transform center, UILabel statusLabel, GameObject restart)
    {
        m.ClearItems();
        compact = Settings.CompactView.Value;
        Lists.SetRows(m, compact ? CompactHeight : FullHeight, compact ? CompactGap : FullGap);
        cards.Clear();
        configureButtons.Clear();
        Menu = m;
        status = statusLabel;
        restartButton = restart;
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
        configured = Settings.LastConfigured.Value;
        IEnumerable<Switches.Mod> shown = Settings.Filter.Value switch
        {
            ModFilter.Enabled => mods.Where(x => !x.WantOff),
            ModFilter.Disabled => mods.Where(x => x.WantOff),
            _ => mods,
        };
        shown = Settings.Order.Value == ModOrder.Recent
            ? shown.OrderByDescending(x => Settings.Configured(x.Guid)).ThenBy(x => x.Name)
            : shown.OrderBy(x => x.Name);
        foreach (Switches.Mod mod in shown)
            cards[mod] = AddCard(m, template, parts, mod);
        if (cards.Count == 0)
        {
            KAWidget note = Rows.AddButton(m, template, "NoMods", Settings.Filter.Value == ModFilter.Disabled ? "No mods are off" : "No mods are on");
            note.transform.Find("Background")?.gameObject.SetActive(false);
            Rows.SetLabelColor(note, DescriptionColor);
        }
        Refresh();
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
        float w = Lists.RowWidth(m), height = compact ? CompactHeight : FullHeight, top = height / 2, left = -w / 2;
        float art = compact ? CompactArt : 1;
        // The card itself isn't a button: no button look, hover or press effects. Its collider stays, for dragging.
        card.transform.Find("Background")?.gameObject.SetActive(false);
        card._HoverInfo = new KASkinInfo();
        if (card is KAButton button)
        {
            button._PressInfo = new KASkinInfo();
            button._ClickInfo = new KASkinInfo();
        }
        card.GetComponent<BoxCollider>().size = new Vector3(w, height, 1);

        if (parts.Frame != null)
        {
            UISprite frame = Object.Instantiate(parts.Frame.gameObject, card.transform).GetComponent<UISprite>();
            frame.name = "Frame";
            frame.gameObject.SetActive(true);
            frame.enabled = true; // template widgets are hidden by disabling them
            frame.transform.localPosition = Vector3.zero;
            frame.transform.localScale = new Vector3(art, art, 1);
            frame.width = (int)(w / art);
            frame.height = (int)(height / art);
            frame.depth = 0;
            Lists.Count(frame.gameObject);
        }

        // [checkbox] [title / description] [Configure], centred vertically. The labels shrink to fit a fixed box, so text
        // never leaves the frame.
        const float titleHeight = 30, gap = 4, checkSpace = 42;
        float middle = compact ? 3.7f : 5.6f; // between the frame's gold lines (its art has more shadow below than above)
        bool configurable = parts.Button != null && HasSettings(mod);
        float buttonHalfWidth = compact ? 49 : 54, buttonX = w / 2 - (compact ? 15 : 20) - buttonHalfWidth;
        float textLeft = left + Pad + checkSpace, textRight = configurable ? buttonX - buttonHalfWidth - 14 : w / 2 - Pad;
        int textWidth = (int)(textRight - textLeft);
        UILabel title = card.transform.Find("Label").GetComponent<UILabel>();
        title.supportEncoding = true; // version and status are coloured inline
        if (compact)
            Place(title, UIWidget.Pivot.Left, new Vector3(textLeft, middle - 0.7f, 0), textWidth, (int)titleHeight, 24, 1);
        else
        {
            float titleTop = top - InsetTop, descriptionTop = titleTop - titleHeight - gap, bottom = -top + InsetBottom;
            Place(title, UIWidget.Pivot.TopLeft, new Vector3(textLeft, titleTop, 0), textWidth, (int)titleHeight, 24, 1);
            UILabel description = Object.Instantiate(title.gameObject, card.transform).GetComponent<UILabel>();
            description.name = "Description";
            Place(description, UIWidget.Pivot.TopLeft, new Vector3(textLeft, descriptionTop, 0), textWidth, (int)(descriptionTop - bottom), 18, 2);
            description.supportEncoding = false;
            description.color = DescriptionColor;
            Lists.Count(description.gameObject);
        }

        if (parts.Check != null && mod.Guid != Plugin.Guid)
            AddCheckbox(m, card, parts.Check, mod, new Vector3(left + Pad + 12, middle, 0), compact ? CompactHeight + CompactGap : 60);
        if (configurable)
            AddConfigure(m, card, parts.Button, mod, new Vector3(buttonX, middle, 0));
        return card;
    }

    /// <summary>Positions a label by its left edge (<see cref="UIWidget.Pivot.Left"/>) or its top-left corner.</summary>
    private static void Place(UILabel label, UIWidget.Pivot pivot, Vector3 position, int width, int height, int fontSize, int lines)
    {
        label.pivot = pivot;
        label.alignment = NGUIText.Alignment.Left;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.maxLineCount = lines;
        label.width = width;
        label.height = height;
        label.fontSize = fontSize;
        label.depth = 2;
        label.transform.localPosition = position;
    }

    private static void AddCheckbox(UiSettingsMenu m, KAWidget card, Transform template, Switches.Mod mod, Vector3 position, float height)
    {
        GameObject box = Object.Instantiate(template.gameObject, card.transform);
        box.name = "Switch";
        box.SetActive(true);
        box.transform.localPosition = position;
        box.transform.localScale = Vector3.one;
        UISprite sprite = box.GetComponent<UISprite>();
        sprite.enabled = true;
        sprite.depth = 3;
        Lists.Count(box);
        box.AddComponent<BoxCollider>().size = new Vector3(70, height, 1);
        box.AddComponent<UIDragScrollView>().scrollView = m.GetComponent<KAUIDraggablePanel>();
        // Not a KAWidget, so NGUI's click goes straight to this listener (not the card).
        UIEventListener.Get(box).onClick += _ => ModsTab.Guard(() => OnSwitchClicked(mod));
    }

    /// <summary>A small copy of the "Default" button. As a child KAWidget it registers with the card, and its clicks
    /// reach the list's KAUIMenu.OnClick (see <see cref="OnClick"/>).</summary>
    private static void AddConfigure(UiSettingsMenu m, KAWidget card, Transform template, Switches.Mod mod, Vector3 position)
    {
        float scale = compact ? CompactButtonScale : ButtonScale;
        position.y += scale * 0.6f; // the rim is that much off its middle
        GameObject button = Lists.CopyButton(template, card.transform, "BtnConfigure", "Configure", position, scale);
        if (compact)
        {
            // Lower, with its text as readable as before: the face and the metal rim around it, whose height is otherwise
            // tied to its width. 10 is as far as the rim's corners allow.
            foreach (UISprite part in button.GetComponentsInChildren<UISprite>(true))
            {
                part.keepAspectRatio = UIWidget.AspectRatioSource.Free;
                part.height -= 10;
            }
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
        Lists.SetHeight(Menu, waiting.Count > 0 ? ModsTab.ListHeight - ModsTab.StatusHeight : ModsTab.ListHeight);
        bool canRestart = waiting.Count > 0 && Switches.PatcherInstalled;
        restartButton?.SetActive(canRestart);
        if (canRestart)
            ModsTab.Guard(Restarter.Prepare);
        if (waiting.Count == 0)
            status.text = ""; // only ever say something when a restart is needed
        else if (!Switches.PatcherInstalled)
        {
            status.text = "These changes need the ModSwitch patcher in BepInEx/patchers";
            status.color = WarningColor;
        }
        else
        {
            status.text = "Restart required: " + string.Join(", ", waiting.Select(m => $"{m.Name} turns {(m.WantOff ? "off" : "on")}").ToArray());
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
        Switches.Set(mods, list, on); // a failed hook is logged and simply stays pending
        if (Menu == null || !Menu.gameObject.activeInHierarchy)
            return;
        Refresh();
        Lists.Reveal(Menu, cards[list.Last()]); // the status line may have come up over it
    }

    private static string Names(IEnumerable<Switches.Mod> list) => string.Join(", ", list.Select(m => m.Name).ToArray());
}

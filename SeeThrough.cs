using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.ModSettings;

/// <summary>
/// The eye in the settings popup's top left corner. A click hides both windows' backgrounds and the dimming behind them,
/// leaving the settings, the eye, the X and the scrollbar over the game, for settings that change what it looks like;
/// another click brings them back. Each mod's popup remembers its own state.
/// </summary>
internal static class SeeThrough
{
    /// <summary>What the game puts over everything behind an open popup, normally a light dimming. This one can't be
    /// seen, but at zero NGUI would skip it and let clicks through to the game.</summary>
    private static readonly Color ClearMask = new(1, 1, 1, 0.02f), UsualMask = new(0.5f, 0.5f, 0.5f, 0.5f);

    // the popup's own frame and its title (copies of the Hotkeys popup's)
    private static readonly string[] Backgrounds = { "Anchor-Center/DBBacking", "Anchor-Center/TxtHeading" };
    private const string EyeName = "BtnSeeThrough";
    private const int EyeSize = 128;

    private static ConfigEntry<string> saved;
    private static Texture2D open, crossed;

    /// <summary>Adds the eye to a new popup.</summary>
    public static void AddEye(UiOptions ui, UiHotkeys popup, Vector3 position, string mod)
    {
        Transform content = popup.transform.Find("Anchor-Center");
        var eye = new GameObject(EyeName) { layer = content.gameObject.layer };
        eye.transform.SetParent(content, false);
        eye.transform.localPosition = position;

        // the Settings window's gear sits on this disc
        if (ui.transform.Find("Anchor-Center/BkgTitle/IcoSettings/Backing") is { } disc)
        {
            UISprite backing = Object.Instantiate(disc.gameObject, eye.transform).GetComponent<UISprite>();
            backing.transform.localPosition = Vector3.zero;
            backing.enabled = true;
            backing.depth = 4;
        }
        var icon = new GameObject("Icon") { layer = eye.layer };
        icon.transform.SetParent(eye.transform, false);
        var texture = icon.AddComponent<UITexture>();
        texture.shader = Shader.Find("Unlit/Transparent Colored");
        texture.width = texture.height = 44;
        texture.depth = 5;

        eye.AddComponent<BoxCollider>().size = new Vector3(66, 66, 1);
        var scale = eye.AddComponent<UIButtonScale>();
        scale.hover = Vector3.one * 1.08f;
        scale.pressed = Vector3.one * 0.95f;
        UIEventListener.Get(eye).onClick += _ => ModsTab.Guard(() =>
        {
            List<string> hidden = HiddenFor();
            if (!hidden.Remove(mod))
                hidden.Add(mod);
            saved.Value = string.Join(",", hidden.ToArray()); // BepInEx writes the file on every change
            Apply(ui, popup, mod);
        });
    }

    /// <summary>Shows the popup the way the player last chose for this mod.</summary>
    public static void Apply(UiOptions ui, UiHotkeys popup, string mod)
    {
        bool on = HiddenFor().Contains(mod);
        KAUI.RemoveExclusive(popup); // or it would keep the mask it has
        KAUI.SetExclusive(popup, on ? ClearMask : UsualMask);
        Hide(ui, popup.transform, on);
        if (popup.transform.Find("Anchor-Center/" + EyeName + "/Icon")?.GetComponent<UITexture>() is { } icon)
            icon.mainTexture = on ? crossed ??= DrawEye(true) : open ??= DrawEye(false);
    }

    /// <summary>GUIDs of the mods whose popup has its background hidden.</summary>
    private static List<string> HiddenFor()
    {
        saved ??= Chainloader.PluginInfos[Plugin.Guid].Instance.Config.Bind("Settings popups", "Background hidden for", "",
            "The mods (GUIDs, comma-separated) whose settings popup shows the game behind it: the eye in the popup's corner.");
        return saved.Value.Split(',').Select(s => s.Trim()).Where(s => s != "").ToList();
    }

    /// <summary>Hides or shows the Settings window behind the popup, and the popup's own background.</summary>
    public static void Hide(UiOptions ui, Transform popup, bool on)
    {
        ui.transform.Find("Anchor-Center").gameObject.SetActive(!on);
        foreach (string name in Backgrounds)
            popup?.Find(name)?.gameObject.SetActive(!on);
    }

    /// <summary>A white eye (the game has none), crossed out or not. Each shape is a distance to its edge, so they come out smooth.</summary>
    private static Texture2D DrawEye(bool crossedOut)
    {
        const float halfWidth = 0.88f, halfHeight = 0.54f, line = 0.075f, iris = 0.27f;
        const float radius = (halfWidth * halfWidth + halfHeight * halfHeight) / (2 * halfHeight), offset = radius - halfHeight; // two arcs
        var pixels = new Color32[EyeSize * EyeSize];
        for (int y = 0; y < EyeSize; y++)
            for (int x = 0; x < EyeSize; x++)
            {
                var p = new Vector2((x + 0.5f) / EyeSize * 2 - 1, (y + 0.5f) / EyeSize * 2 - 1);
                float lids = Mathf.Max(Vector2.Distance(p, new Vector2(0, -offset)), Vector2.Distance(p, new Vector2(0, offset))) - radius;
                float shape = Mathf.Min(Mathf.Abs(lids) - line, p.magnitude - iris);
                shape = Mathf.Max(shape, 0.085f - Vector2.Distance(p, new Vector2(0.1f, 0.1f))); // the glint
                if (crossedOut)
                {
                    float along = Mathf.Clamp((p.x + p.y) / 2, -0.66f, 0.66f), slash = Vector2.Distance(p, new Vector2(along, along));
                    shape = Mathf.Min(Mathf.Max(shape, 0.2f - slash), slash - line); // with a gap on both sides
                }
                pixels[y * EyeSize + x] = new Color(1, 1, 1, Mathf.Clamp01(0.5f - shape * EyeSize / 2));
            }
        var texture = new Texture2D(EyeSize, EyeSize, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontUnloadUnusedAsset };
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }
}

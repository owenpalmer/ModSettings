# Mod Settings

A **Mods** tab in School of Dragons' Settings window (SoDOff, PC): every installed mod with an on/off switch, and a
settings popup for each one, built from the game's own buttons, sliders and dropdowns. A setting you've changed shows a
reset arrow beside it that puts its default back.

## Install
1. You need [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) in the game folder (the one with `DOMain.exe`).
2. Download `ModSettings-x.y.z.zip` from the [latest release](https://github.com/owenpalmer/ModSettings/releases/latest)
   and unzip it into that folder.
3. Start the game: Settings > Mods.

## Uninstall
Switch any mods you turned off back on first (or rename their `.dll.disabled` files back to `.dll`), then delete
`BepInEx/plugins/ModSettings` and `BepInEx/patchers/ModSwitch`.

How it works, and how to build it: [DEVELOPMENT.md](DEVELOPMENT.md). MIT licence.

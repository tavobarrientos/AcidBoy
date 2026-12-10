# SteamOS and Steam Deck

AcidBoy's desktop app runs on SteamOS as a single AppImage file: no installer, no .NET to set up. Add it to
Steam and it starts from Gaming Mode like any other game, with the Deck's controls.

## Install

Do this once, in **Desktop Mode** (Steam button > Power > Switch to Desktop):

1. Open the [releases page](https://github.com/tavobarrientos/AcidBoy/releases) in a browser and download
   `AcidBoy-<version>-x86_64.AppImage` from the newest release. Put it somewhere it can stay, such as
   `~/Applications`.
2. Make it executable: right-click it in Dolphin, choose **Properties > Permissions**, and tick
   **Is executable**. Or, in a terminal:

   ```sh
   chmod +x ~/Applications/AcidBoy-*-x86_64.AppImage
   ```

3. Double-click it. With no ROM the menu opens; choose **Open ROM...** and pick a `.gb`, `.gbc` or `.sgb` file
   (it lists `.gba` files too, which play once the Game Boy Advance core is finished).

To update, download the newer AppImage and point Steam's shortcut at it (below), or give the new file the
old one's name.

## Play from Gaming Mode

Still in Desktop Mode, add AcidBoy to Steam as a non-Steam game:

1. In Steam, choose **Games > Add a Non-Steam Game to My Library...**.
2. Click **Browse...**, set the file type to **All files**, select the AppImage and click **Add Selected Programs**.
3. Optional: in the shortcut's **Properties**, rename it to *AcidBoy*. To open one game straight away,
   put its path in **Launch options**, in quotes; any other [command-line option](desktop-app.md#command-line)
   works there too.

Switch back to Gaming Mode (the **Return to Gaming Mode** icon on the desktop). AcidBoy is in your library under
**Non-Steam**.

## Controls

Steam Input hands the Deck's built-in controls to AcidBoy as a standard gamepad, so the defaults work:
the A/B buttons, the D-pad and the left stick play, View is Select and Menu is Start. Bindings follow the
**button position**, as on every controller ([Desktop app › Controls](desktop-app.md#controls)).

- **Open AcidBoy's menu** with **View + Menu** together. The Steam button belongs to Steam, so the Guide
  button shortcut does not reach AcidBoy.
- **Typing** (online chat, names, server addresses): press **Steam + X** for the on-screen keyboard.
- **Outside Steam** (the AppImage started from Dolphin), the built-in controls act as a mouse and keyboard.
  Start AcidBoy from Steam to play with them, even in Desktop Mode.
- **External controllers** work through SDL3 as on any PC. If Steam Input remaps one oddly, turn Steam Input
  off for AcidBoy in the shortcut's controller settings. See
  [Desktop app › Controllers](desktop-app.md#controllers-input) and the README's
  *Controller support in detail*.

## Settings and saves

Settings live in `~/.config/AcidBoy` (`settings.json`, plus `gamecontrollerdb.txt` for controllers you set up).
Battery saves sit next to each ROM as a `.sav` file, so keep your ROMs in a folder you can write to.

## AcidBoy Online

Browser sign-in (GitHub, Discord, Google) opens a web page and returns to the emulator, which Gaming Mode
cannot do. Sign in **once from Desktop Mode**; Gaming Mode then stays signed in. Username and password
sign-in works in either mode. See [Online client](online-client.md).

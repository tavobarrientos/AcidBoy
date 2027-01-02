# SteamOS and Steam Deck

AcidBoy's desktop app runs on SteamOS as a single AppImage file: no installer, no .NET to set up. Add it to
Steam and it starts from Gaming Mode like any other game, with the Deck's controls.

## Tested devices

| Device | What was tried |
|---|---|
| ROG Ally X (SteamOS 3.9) | Gaming Mode at 1920x1080, the built-in controls through Steam Input, GB, GBC and GBA games, games on the SD card, saves, the on-screen keyboard, and sleep and wake. Rumble was not tried. |

Other handhelds with SteamOS, the Steam Deck included, should work the same way but haven't been tried yet.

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

3. Double-click it. With no ROM the menu opens; choose **Open ROM...** and pick a `.gb`, `.gbc`, `.sgb` or `.gba`
   file.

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

In Gaming Mode AcidBoy **starts fullscreen** without changing the saved setting, so Desktop Mode keeps its window.
`--fullscreen` or `--windowed` in the launch options chooses for that shortcut. Steam's **Exit game** quits normally:
the battery save, the auto state and the settings are written first.

## Controls

Steam Input hands the Deck's built-in controls to AcidBoy as a standard gamepad, so the defaults work:
the A/B buttons, the D-pad and the left stick play, View is Select and Menu is Start. Bindings follow the
**button position**, as on every controller ([Desktop app › Controls](desktop-app.md#controls)).

- **Open AcidBoy's menu** with **View + Menu** together. The Steam button belongs to Steam, so the Guide
  button shortcut does not reach AcidBoy.
- **Menus:** the D-pad or left stick moves, **A** selects, **B** goes back, **L1/R1** page up and down.
- **Typing:** text fields and the online chat show an [on-screen keyboard](#typing) when you use the controls.
  Steam's own keyboard (**Steam + X**) works too.
- **Challenges and invitations:** answer them under **View + Menu > Online**; the notification says so.
- **Outside Steam** (the AppImage started from Dolphin), the built-in controls act as a mouse and keyboard.
  Start AcidBoy from Steam to play with them, even in Desktop Mode.
- **External controllers** work through SDL3 as on any PC. If Steam Input remaps one oddly, turn Steam Input
  off for AcidBoy in the shortcut's controller settings. See
  [Desktop app › Controllers](desktop-app.md#controllers-input) and the README's
  *Controller support in detail*.

### Typing

The on-screen keyboard appears when the last input came from a controller, on every system. Typing on a real
keyboard hides it again.

| Control | What it does |
|---|---|
| D-pad | Move between keys, wrapping at the edges |
| **A** | Press the key |
| **X** | Delete the last character |
| **Y** | Shift: a capital for one letter; the digits turn into symbols |
| **Menu** (Start) | OK, or send in the chat |
| **B** | Cancel, or back to the game from the chat |

### SD cards

In the file browser, **X** goes to the parent folder and **Y** to **Places**: your home folder, SD cards and USB
drives (under `/run/media`), anything mounted under `/media` or `/mnt`, and the root of the file system. Going up
from `/` reaches Places too.

## Settings and saves

Settings live in `~/.config/AcidBoy` (`settings.json`, plus `gamecontrollerdb.txt` for controllers you set up).
Battery saves sit next to each ROM as a `.sav` file, so keep your ROMs in a folder you can write to.

## AcidBoy Online

Browser sign-in (GitHub, Discord, Google) opens a web page and returns to the emulator, which Gaming Mode
cannot do. Sign in **once from Desktop Mode**; Gaming Mode then stays signed in. Username and password
sign-in works in either mode. See [Online client](online-client.md).

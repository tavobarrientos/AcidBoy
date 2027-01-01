# Desktop app (`AcidBoy.Desktop`)

The `acidboy` program: window, graphics and audio through [Raylib-cs](https://github.com/ChrisDill/Raylib-cs),
gamepads through [SDL3](https://github.com/ppy/SDL3-CS), plus the menus, the link cable and the AcidBoy Online client.

## Main loop

`DesktopApp` is the hub. Each iteration:

1. reads input and the menu or chat UI, or the hotkeys;
2. `Emulate()`: polls the online client and the network link (even when paused or in a menu),
   then runs frames until `AudioOutput` has about 50 ms of sound queued. Emulation is therefore
   **paced by audio**; without an audio device it falls back to a frame-rate cap;
3. draws the game, the chat overlay, the menu, notifications and the link indicator.

`StepFrame` has four paths:
- **mirrored network link** (the same game on both sides): `NetworkLink.RunMirroredFrame` with player 1's buttons
  as a mask; both consoles run here, the partner's hidden (a copy from `EmulatorSession.CreateCopy`, which writes no
  file), and only this player's console is shown and heard. Resetting or loading a game ends the fast link, and the
  game goes on alone;
- **classic network link:** `NetworkLink.Run`;
- **local link:** two consoles interleaved in 8 slices per frame;
- **plain:** `RunFrame`.

`EmulatorSession` owns one loaded ROM and its save file.

## Menu

**Esc** or **F1** (gamepad: Guide, or Select+Start together) pauses and opens the menu:

| Item | What it does |
|---|---|
| Resume, Reset game, Quit | (Ctrl+Q quits from anywhere) |
| Open ROM... | Built-in file browser (also Ctrl+O): folders and `.gb`/`.gbc`/`.sgb`/`.gba` (Game Boy and Game Boy Advance games; ROMs can also be dropped onto the window), drive list on Windows and places (home, SD cards, mounts) elsewhere, Backspace for the parent folder, type a letter to jump; on a controller, X is the parent folder and Y the drives or places |
| Recent ROMs | The last 10 games |
| Link cable... | Two games in one window, or host, find (on the local network) or join a direct network game ([Link cable](link-cable.md)). Game Boy and Game Boy Advance games, two players, each linked only with a game for the same console: a second game for the other console is refused, and loading a game for the other console unplugs the cable (`LinkRules`). **Network link** (Fast when possible / Classic only, `FastNetworkLink` in `settings.json`, on by default) decides whether this side offers a fast, mirrored link, used when both players run the same game (Game Boy or GBA); it applies to the next link. The status line and the corner indicator of a GBA network link, or a fast Game Boy one, say "Fast link, input delay N frames" or "Classic link" (`LinkModeText`) |
| Save state... / Load state... | The game's slots with a picture and the date each was saved (Load state also lists Auto). Off while linked ([Save states](save-states.md)) |
| Export state... / Import state... | Copy a filled slot to a folder (it starts in the last export folder, `StatesExportFolder` in `settings.json`, or Documents) as `<game> - slot N - <date>.state`, or put a `.state` file of this game into a slot 1-9, asking before replacing one. Dropping a `.state` file on the window imports it too. Import is off while linked; neither loads anything ([Moving states between devices](save-states.md#moving-states-between-devices)) |
| Online... | AcidBoy Online ([Online client](online-client.md)). Game Boy and Game Boy Advance games. A GBA game links online only with the same game (`LinkRules.OnlineGameProblem` compares the SHA-1 in the lobby's `GameInfo`): **Challenge to link** and a challenge's **Accept** are off with the reason, and such a challenge is declined at once with a toast. Online links set `NetworkLink.RequireMirroring`, so a GBA match is always a fast link. Loading a game during an online match unplugs the cable, unless it is a Game Boy game |
| Settings | Below |

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/menu.png" alt="Main menu" width="400"><br><sub>Main menu</sub></td>
    <td align="center"><img src="../../public/screenshots/file-browser.png" alt="Open ROM file browser" width="400"><br><sub>Open ROM</sub></td>
  </tr>
</table>

The menu toolkit (`Ui/`) is immediate-mode:
- `MenuSystem` keeps a stack of `MenuScreen`s built from `MenuItem`s (label, value, hint, enabled, activate, adjust).
- `LiveMenuScreen` rebuilds its items when the data they show changes.
- `UiInput` merges keyboard, mouse and every controller.

Text is drawn with a system TrueType font (`UiText`: Segoe UI, Arial, DejaVu or Noto) so accents
and Greek/Cyrillic letters display. Without one, it falls back to raylib's ASCII font.

## Settings

| Setting | Values |
|---|---|
| Hardware model | Game Boy games: Auto, DMG, MGB, CGB, AGB, SGB, SGB2 (applies on load or reset). AGB is listed as "Game Boy Color games on a GBA": it runs Game Boy games the way a GBA does, it doesn't emulate the GBA |
| DMG palette | Green, Gray, Pocket, Light (original, monochrome Game Boy games) |
| SGB border | The Super Game Boy frame (Game Boy games) |
| GBA BIOS | Built-in, or a Game Boy Advance BIOS file you choose (below) |
| Window scale, fullscreen, volume, fast-forward speed | |
| Auto resume | Write the auto state when a game closes, and offer it when the game opens again (on by default; Esc at the question starts fresh). States are kept in `<settings folder>/states/<sha1>/`; `StatesFolder` in `settings.json` moves them |
| Video effects... | Filter (Scanlines, LCD grid, CRT, Smooth), effect strength, frame blending, color correction (below) |
| Controls... | Remap every action for keyboard and gamepad; swap gamepad A/B |
| Controllers... | Players 1-4, stick sensitivity, rumble, setup for unrecognized controllers |
| Restore defaults | Everything except recent ROMs, controller assignments, link addresses and the online sign-in (the GBA BIOS goes back to built-in) |

**GBA BIOS.** Game Boy Advance games boot with AcidBoy's built-in (HLE) BIOS, which needs no file and skips the
intro. **Settings > GBA BIOS** shows the file in use or "Built-in" and opens a small menu: **Choose file...** (a file
browser that lists every file, since BIOS dumps have any name, often `gba_bios.bin`) and **Use the built-in BIOS**.
Only the size is checked: a file that isn't exactly 16 KB is refused with a message and the old setting stays.
The choice applies when a GBA game is loaded or reset; a real BIOS boots from address 0 and shows its intro. If the
saved file is later missing or changed size, the game runs with the built-in BIOS and a message says so once.
`--gba-bios <file>` overrides the setting for one run ("(cmd line)" next to the file name). AcidBoy includes no BIOS.
The setting is `GbaBiosPath` in `settings.json` (null for built-in), and `AcidBoy.Client.GbaBiosFile` does the check.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/settings.png" alt="Settings menu" width="400"><br><sub>Settings</sub></td>
    <td align="center"><img src="../../public/screenshots/video-effects.png" alt="Video effects menu" width="400"><br><sub>Video effects</sub></td>
  </tr>
</table>

Filters run in a GLSL 3.30 shader; if a GPU can't compile it, the picture is drawn unfiltered.

**Color correction** gives a color game the softer colors of its console's screen. The emulator says which screen
it has (`IEmulator.ColorCorrection`): `Gbc` for a Game Boy game on a color model (CGB or AGB), `Gba` for Game Boy
Advance games, and `None` for monochrome and Super Game Boy pictures, which are left alone. `VideoEffects.CorrectionFor` combines that with
the setting, and the shader's `colorCorrection` uniform is 0 (none), 1 (GBC) or 2 (GBA). The GBA matrix comes from
libretro's [`gba-color`](https://github.com/libretro/slang-shaders/blob/master/handheld/shaders/color/gba-color.slang)
shader (sRGB profile). The mobile app uses the same formulas.

Settings are saved in `settings.json`:

| System | Folder |
|---|---|
| Windows | `%APPDATA%\AcidBoy` |
| macOS | `~/Library/Application Support/AcidBoy` |
| Linux, SteamOS | `~/.config/AcidBoy` |

Command-line options override settings for one run only. New settings fields must also be handled in
`Settings.Normalize()` and `RestoreDefaults()`.

## Controls

| Button | Keyboard | Gamepad |
|---|---|---|
| D-pad | Arrow keys | D-pad / left stick |
| A | X | Right face button (Xbox B, Circle, Switch A) |
| B | Z | Bottom or left face button |
| Start | Enter | Start / Menu / Options / + |
| Select | Backspace or Right Shift | Back / View / Share / - |
| L (Game Boy Advance games) | A | Left shoulder |
| R (Game Boy Advance games) | S | Right shoulder |
| Fast forward (hold) | Tab | Right trigger, and the right shoulder in Game Boy games |

**The shoulder rule.** The right shoulder is bound to both R and Fast forward. In Game Boy games it fast-forwards, as
it always has, and the left shoulder does nothing (the Game Boy core ignores L and R). In Game Boy Advance games a
game button wins: while the running game has L and R (`Buttons.HasShoulders`), `DesktopApp` sets
`InputManager.ShouldersAreButtons`, and a key or control bound to L or R then triggers no hotkey. Fast forward is
left with the right trigger and Tab. Settings files from older versions get the L and R defaults through
`Normalize()`.

Other keys:

| Key | Action |
|---|---|
| **P** | Pause |
| **R** | Reset |
| **B** | Toggle the SGB border |
| **F11** | Fullscreen |
| **F2** | Switch the game you control in a two-game link |
| **F5** / **F8** | Save / load a state in the current slot ([Save states](save-states.md)) |
| **F6** / **F7** | Previous / next state slot |
| **T** | Online chat |
| **Y** / **N** | Answer a challenge or invite pop-up |
| **F9** | RAM dump (Debug builds only) |

All game and hotkey actions can be remapped in **Settings > Controls...**, where L and R are listed as "L (GBA)" and
"R (GBA)". A key or control drives at most one game button and one hotkey: binding it to a game button takes it from
the other game buttons, and binding it to a hotkey takes it from the other hotkeys, so R and Fast forward can share the
right shoulder.

<img src="../../public/screenshots/controls.png" alt="Controls screen: every action with its keyboard and gamepad bindings" width="480">

Gamepad bindings are by **button position**, so the defaults mirror the Game Boy's A-right/B-left
layout on every controller. Labels come from the controller type. Menu confirm and cancel swap on
Nintendo pads.

### Controllers (`Input/`)

- **Backends:** SDL3 (`SdlInput`) is the main one. It has drivers for Xbox, PlayStation 4/5, the Switch Pro
  Controller and Joy-Cons, and a database of thousands more. Raylib (`RaylibInput`) is the fallback if
  SDL3 can't load; it has no rumble, no LEDs and no setup screen.
- **Players:** `InputManager` maps bindings to actions per player. The keyboard is always player 1;
  players 2-4 are used by Super Game Boy multi-player games and by the second game in a local link.
- **Unrecognized controllers:** set them up in Settings → Controllers → set up. The result is written
  as an SDL mapping to `gamecontrollerdb.txt` next to `settings.json`.

<img src="../../public/screenshots/controllers.png" alt="Controllers screen" width="480">

## Video (`Video/`)

`GameView` holds a texture and a `FrameBlender` per displayed console. `VideoEffects` holds the shader.
Line effects fade out below 3x scale, where they would only cause aliasing.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/gameplay-cgb.png" alt="Unfiltered picture" width="400"><br><sub>Filter: None</sub></td>
    <td align="center"><img src="../../public/screenshots/filter-crt.png" alt="CRT filter" width="400"><br><sub>Filter: CRT</sub></td>
  </tr>
</table>

## Command line

```
acidboy [rom] [--model dmg|mgb|cgb|agb|sgb|sgb2] [--dmg] [--no-border] [--gray] [--gba-bios file] [--scale n]
        [--fullscreen | --windowed] [--filter none|scanlines|lcd|crt|smooth] [--mute] [--load-state file | --resume]
        [--link-local rom2 | --link-host [port] | --link-join host[:port]] [--server url]
acidboy rom --headless [--seconds n] [--screenshot out.png] [--wav out.wav] [--load-state file] [--save-state file]
acidboy rom --benchmark [--seconds n] [--wav out.wav]
acidboy --ram-diff a.ram b.ram
```

| Option | Meaning |
|---|---|
| `--model`, `--dmg` | Console to emulate (default: auto) |
| `--no-border`, `--gray`, `--scale`, `--filter`, `--mute` | Display and sound for this run |
| `--fullscreen`, `--windowed` | Start that way for this run, without changing the saved setting. SteamOS Gaming Mode starts fullscreen by itself |
| `--gba-bios <file>` | Boot Game Boy Advance games with this BIOS file (16 KB) for this run. Headless runs refuse a file of the wrong size (exit code 1); windowed, it falls back to the built-in BIOS with a message |
| `--link-local <rom>` | Link a second game side by side in this window (a game for the same console) |
| `--link-host [port]`, `--link-join <addr>` | Direct network link (default port 5738) |
| `--server <url>` | AcidBoy Online server for this run. Its sign-in is saved only if the server is in your list (Online > Servers) |
| `--headless` | No window, and no `.sav` read or written; prints serial output, stops early on Blargg `Passed`/`Failed`, the Mooneye success signature or the end of a jsmolka GBA test (`jsmolka: passed` / `jsmolka: failed test N`) |
| `--seconds`, `--screenshot` | Headless: maximum emulated seconds; save the last frame as an image |
| `--benchmark` | Headless, for the whole `--seconds` without stopping early; prints the frames, wall time, speed against real time and gen-0 garbage collections |
| `--wav <path>` | Headless or benchmark: record the run's sound as a 16-bit stereo WAV (48 kHz) and print its frames, peak, RMS and clipped samples |
| `--load-state <file>` | Start the game from this state file (windowed or headless) |
| `--save-state <file>` | Headless: write the state at the end of the run |
| `--resume` | Start the game from its auto state |
| `--experimental-gba` | Accepted for old scripts and ignored: it prints a note, since Game Boy Advance ROMs open without it. See [Game Boy Advance core](gba-core.md) |
| `--ram-diff <a> <b>` | Compare two RAM dumps ([Win detection](win-detection.md#adding-a-game)) |

## Standalone builds

Every [release](https://github.com/tavobarrientos/AcidBoy/releases) has ready-made builds: a zip for Windows,
`AcidBoy.app` for macOS (Apple Silicon and Intel), a tar.gz and an AppImage for Linux. They are self-contained,
so they don't need .NET. The macOS app isn't notarized: the first time, right-click it and choose **Open**. To
build one yourself:

```sh
dotnet publish src/AcidBoy.Desktop -c Release -r win-x64   --self-contained -p:PublishSingleFile=true
dotnet publish src/AcidBoy.Desktop -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
dotnet publish src/AcidBoy.Desktop -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true   # or osx-x64
```

Raylib-cs ships native libraries for x64 Windows and Linux and both Macs, but not for ARM Windows or ARM Linux,
so those aren't built.

Linux builds need glibc 2.38 or newer (Ubuntu 24.04, Fedora 39, SteamOS 3.7), because Raylib does.

For SteamOS and the Steam Deck (the AppImage, Gaming Mode, Deck controls), see [SteamOS and Steam Deck](steamos.md).

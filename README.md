<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="public/banner-dark.png">
  <source media="(prefers-color-scheme: light)" srcset="public/banner-light.png">
  <img alt="AcidBoy, a Game Boy emulator" src="public/banner-light.png" width="100%">
</picture>

**A Game Boy, Game Boy Color, Super Game Boy and Game Boy Advance emulator, with online play built in.**

Load your games, link up with a friend across the room or across the world, and let AcidBoy keep score.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-latest-239120?logo=csharp&logoColor=white)
![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux%20%7C%20SteamOS%20%7C%20Android%20%7C%20iOS-informational)

[**Website**](https://barrientos.io/AcidBoy/) ·
[**Getting started**](docs/getting-started.md) ·
[**Documentation**](docs/README.md) ·
[**Controls**](#controls) ·
[**Online play**](#acidboy-online) ·
[**Troubleshooting**](docs/troubleshooting.md)

</div>

---

## Highlights

- **Accurate emulation.** It passes Blargg's CPU and timing tests, `dmg-acid2` and `cgb-acid2`.
- **Four consoles in one.** Classic Game Boy, Game Boy Color and Super Game Boy, with SGB palettes, borders and 2-4 player multi-tap, and Game Boy Advance games with sound, saves and the cartridge clock.
- **Link cable.** Play two games side by side in one window or on one phone, over your network (phones and computers together), or over Bluetooth between phones. Game Boy Advance games link too. Two copies of the same game use a fast link, which turns network delay into a little input lag.
- **AcidBoy Online.** Sign in with GitHub, Discord or Google, then chat, add friends and challenge players without forwarding ports. Game Boy and Game Boy Advance games both play online.
- **Automatic win detection.** Tetris, Dr. Mario and Pokémon battles and trades go into your match history and the leaderboards.
- **Works with your controller.** Xbox, PlayStation, Switch, 8BitDo and thousands more, with rumble, player LEDs and a setup wizard for unknown pads.
- **Retro video effects.** Scanlines, LCD grid, CRT curvature, frame blending and color correction for the Game Boy Color and Game Boy Advance screens.
- **On your phone too.** An Android and iOS app with touch controls (D-pad or joystick), skins for portrait and landscape (built in or imported), controller support and its own game library ([Mobile app](docs/emulator/mobile-app.md), [skins](docs/emulator/mobile-skins.md)).
- **Save states.** Nine slots per game with a picture of each, plus an auto slot that resumes a game where you left it, on the desktop and the phone, and state files you can move between them ([Save states](docs/emulator/save-states.md)).
- **Battery saves that work elsewhere.** `.sav` files, including the MBC3 real-time clock, are compatible with VBA-M and BGB.

## Screenshots

<table>
  <tr>
    <td align="center"><img src="public/screenshots/gameplay-cgb.png" alt="Game Boy Color test ROM running" width="400"><br><sub>Game Boy Color</sub></td>
    <td align="center"><img src="public/screenshots/filter-crt.png" alt="The same game with the CRT filter" width="400"><br><sub>CRT filter</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="public/screenshots/menu.png" alt="Main menu" width="400"><br><sub>Main menu</sub></td>
    <td align="center"><img src="public/screenshots/settings.png" alt="Settings menu" width="400"><br><sub>Settings</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="public/screenshots/video-effects.png" alt="Video effects menu" width="400"><br><sub>Video effects</sub></td>
    <td align="center"><img src="public/screenshots/controllers.png" alt="Controllers menu" width="400"><br><sub>Controllers</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="public/screenshots/online-lobby.png" alt="Online lobby with two players" width="400"><br><sub>AcidBoy Online: a channel</sub></td>
    <td align="center"><img src="public/screenshots/online-chat.png" alt="Chat over the running game" width="400"><br><sub>In-game chat</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="public/screenshots/mobile-online-lobby.png" alt="The phone app in an online channel: three players, each with their game and a Challenge button" width="260"><br><sub>AcidBoy Online on a phone: a channel</sub></td>
    <td align="center"><img src="public/screenshots/mobile-online-challenge.png" alt="A link challenge on the phone, with Decline and Accept" width="260"><br><sub>A challenge on the phone</sub></td>
  </tr>
  <tr>
    <td align="center" colspan="2"><img src="public/screenshots/link-cable-local.png" alt="Two games linked side by side in one window" width="806"><br><sub>Link cable: two games in one window (Game Boy and Game Boy Color)</sub></td>
  </tr>
</table>

<sub>Screenshots show Matt Currie's MIT-licensed <a href="https://github.com/mattcurrie/dmg-acid2">dmg-acid2</a> and <a href="https://github.com/mattcurrie/cgb-acid2">cgb-acid2</a> test ROMs.</sub>

## Quick start

**Download:** every [release](https://github.com/tavobarrientos/AcidBoy/releases) has ready-made apps for
Windows, macOS, Linux (including an AppImage for SteamOS and the Steam Deck), Android and iOS (unsigned, for
sideloading), plus the server.

**From source:** you need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- path/to/game.gb
```

Or start it with no arguments and pick a ROM from the menu. You can also drag a ROM onto the window. Game Boy
Advance games (`.gba`) open the same way.

> [!TIP]
> Press **Esc** (or **Guide**, or **Select + Start** on a controller) at any time to open the menu.

On Android or iOS? See the [Mobile app](docs/emulator/mobile-app.md) for installing and building it.

<details>
<summary><b>Building a standalone app</b></summary>

The frontend uses [Raylib-cs](https://github.com/ChrisDill/Raylib-cs) for the window, graphics and audio and
[SDL3](https://github.com/ppy/SDL3-CS) for controllers. Both ship native libraries for x64 Windows and Linux and for both Macs (Raylib-cs has none for ARM Windows or Linux):

```sh
dotnet publish src/AcidBoy.Desktop -c Release -r win-x64     --self-contained -p:PublishSingleFile=true
dotnet publish src/AcidBoy.Desktop -c Release -r linux-x64   --self-contained -p:PublishSingleFile=true
dotnet publish src/AcidBoy.Desktop -c Release -r osx-arm64   --self-contained -p:PublishSingleFile=true   # or osx-x64
```

</details>

## What works

| Component | Notes |
|---|---|
| CPU (SM83) | All opcodes; M-cycle accurate memory timing; HALT bug, EI delay, illegal-opcode lockup |
| PPU | Scanline renderer with per-dot mode/STAT timing; window, sprites, DMG + CGB priority rules |
| CGB | VRAM/WRAM banking, color palettes, BG attributes, HDMA (general + HBlank), double speed |
| SGB | Command packets, palettes and per-cell attributes, VRAM transfers, 256x224 border, MASK_EN, 2-4 player multi-tap |
| APU | 2 square channels (one with sweep), wave, noise; stereo panning; high-pass output filter |
| Timer, Joypad, Serial (link cable: local and network), OAM DMA | Yes |
| AcidBoy Online | Accounts (GitHub / Discord / Google sign-in), public channels, private rooms, chat, friends, challenges, link cable relayed through the server, match history with Pokémon trade and battle results (Emerald included). Game Boy Advance games play online with the same game on both sides, over a fast link |
| Admin dashboard | Web dashboard at `/admin` for staff (GitHub sign-in): live view, stats, players, chat, kick/mute/ban, channels, roles, audit log |
| Game Boy Advance | Plays games with sound and saves in both apps: `.gba` files open like Game Boy games. The core (`AcidBoy.GBA`) has the ARM7TDMI (ARM and Thumb), the memory map and its waitstates, interrupts, timers, DMA, the keypad and an HLE BIOS; the full picture (tile and bitmap backgrounds, sprites, windows, blending, mosaic); sound (the four PSG channels, Direct Sound A and B, the mixer); SRAM, flash and EEPROM saves written as `.sav` files; and the game pak's real-time clock. It passes jsmolka's CPU, system, PPU and save tests, and Pokémon Emerald plays from its intro through a new game to an in-game save that CONTINUE brings back. The desktop file browser lists `.gba` files, the mobile library takes them (up to 32 MiB, names and covers from the GBA database, its own label), L and R are mapped (keys, controller shoulders, touch buttons), the mobile app has a GBA skin, and color correction has a GBA mode. A built-in BIOS runs by default; you can choose your own BIOS file in the settings (none is included). GBA games run at full speed on a mid-range phone (Pokémon Emerald about 4.5x real time, unthrottled, on a Galaxy A17) and at about 20x on a desktop PC. The link cable (Multiplayer and Normal modes) links two GBA games in one window, on one phone or
over LAN/Wi-Fi (a fast, mirrored link when both players run the same game). Over Bluetooth and AcidBoy Online, GBA games link only with the same game, always with a fast link. See [Game Boy Advance core](docs/emulator/gba-core.md) |
| Save states | Game Boy, Game Boy Color, Super Game Boy and Game Boy Advance games, in both apps: slots 1-9 with a picture and the date, and an auto slot written when you leave a game and offered when you open it again. States export and import as files, to move them between the desktop and the phone. A state includes the battery save; the first load in a session backs up the `.sav` to `.sav.bak`. States are off during link cable and online play. See [Save states](docs/emulator/save-states.md) |
| Cartridges | **ROM ONLY**, **MBC1**, **MBC3** (incl. real-time clock and MBC30's 4 MiB ROMs) and **MBC5** (incl. rumble). RAM banking and battery saves for all. Other mappers are rejected with a clear error. |

**Verified with:**
- Blargg `cpu_instrs`, `instr_timing`, `mem_timing` and `halt_bug`;
- `dmg-acid2` and `cgb-acid2`;
- Mooneye `emulator-only/mbc5/*` (all ROM sizes) and `emulator-only/mbc1/*` (except the MBC1M multicart test);
- Game Boy Advance core: jsmolka's `gba-tests` `arm`, `thumb`, `memory`, `bios` (HLE BIOS), `nes` and `save/*` pass, and `ppu/hello`, `ppu/shades` and `ppu/stripes` draw as their sources intend.

### Save files

Battery-backed RAM is saved next to the ROM as `<rom>.sav`.

- **MBC3 cartridges with a clock** append the RTC state in the common 48-byte VBA-M/BGB footer format, so saves work in those emulators too.
- **The clock runs on emulated time.** It pauses and fast-forwards with the game. When a save is loaded, it catches up on the real time that passed since the save was written.
- **Rumble cartridges** (MBC5 types 0x1C-0x1E) vibrate player 1's controllers. Turn this off in Settings > Controllers.
- **Game Boy Advance games** save their SRAM, flash or EEPROM as the raw chip image, the layout mGBA and VBA-M use. Their cartridge clock follows your computer's time; a time the game sets is saved at the end of the `.sav` in mGBA's 16-byte RTC footer and moves on while the game is closed.

## Controls

Default keys (all remappable in **Settings > Controls**):

| Button | Keyboard | Gamepad |
|---|---|---|
| D-pad | Arrow keys | D-pad / left stick |
| A | X | Right face button (Xbox B, Circle, Switch A) |
| B | Z | Bottom or left face button (Xbox A/X, Cross/Square, Switch B/Y) |
| Start | Enter | Start / Menu / Options / + |
| Select | Backspace or Right Shift | Back / View / Share / - |
| L (Game Boy Advance games) | A | Left shoulder |
| R (Game Boy Advance games) | S | Right shoulder |
| Fast forward (hold) | Tab | Right trigger, and the right shoulder in Game Boy games |

In Game Boy games the shoulders work as before: the right one fast-forwards and the left one does nothing. In Game Boy
Advance games they are L and R, so only the right trigger and Tab fast-forward. While a game has L and R, a key or
control bound to L or R presses only that button, even if a hotkey uses it too.

| Hotkey | Action |
|---|---|
| **Esc** / **F1** | Menu |
| **Ctrl+O** | Open ROM |
| **Ctrl+Q** | Quit |
| **P** | Pause |
| **R** | Reset |
| **B** | Toggle the SGB border |
| **F11** | Fullscreen |
| **T** | Online chat |
| **F2** | Switch sides (two games in one window) |
| **F5** / **F8** | Save state / load state, in the current slot |
| **F6** / **F7** | Previous / next state slot |

Gamepad bindings follow button **position**, so A is on the right and B on the left, as on a Game Boy. On Nintendo pads that also matches the printed letters.
To put A on the bottom button instead, use **Settings > Controls > Swap gamepad A and B**.

<details>
<summary><b>Controller support in detail</b></summary>

AcidBoy reads controllers through SDL3. SDL3 has its own drivers for:
- Xbox controllers;
- PlayStation 4 and 5 (USB and Bluetooth);
- the Switch Pro Controller and Joy-Cons (two Joy-Cons act as one controller; a single one works held sideways).

Its built-in database recognizes thousands more, such as 8BitDo and GameSir. Controllers can be plugged in and out at any time.

**Settings > Controllers...** shows them and lets you:

- **Assign each controller to player 1-4.** The keyboard is always player 1; players 2-4 are only used
  by Super Game Boy multi-player games. A new controller takes the first free player, and each controller is
  remembered, so it gets the same player next time. Switch and PS5 controllers show their player number on their
  LEDs. Press Enter to vibrate a controller and see which one it is.
- **Set the stick/trigger sensitivity** and turn rumble on or off.
- **Set up an unrecognized controller.** Press each button when asked (Space skips a missing button).
  "Remap a controller..." does the same for a recognized controller with wrong buttons. The result is
  saved as an SDL mapping in `gamecontrollerdb.txt` next to `settings.json`. You can also paste lines
  from the community [SDL_GameControllerDB](https://github.com/mdqinc/SDL_GameControllerDB) there.

If SDL3 cannot be loaded, AcidBoy falls back to Raylib's basic gamepad support: no rumble, no LEDs and
no setup screen. If Steam is running, Steam Input may take over a controller. Disable it for AcidBoy if
buttons behave oddly. On a Steam Deck keep it on: it is what hands the Deck's controls to AcidBoy
([SteamOS and Steam Deck](docs/emulator/steamos.md#controls)).

**Typing with a controller:** text fields and the online chat show an on-screen keyboard when the last input came from a
controller. Move with the D-pad and press keys with A; X deletes, Y is Shift and Start is OK.

</details>

## Menu and settings

Press **Esc** or **F1** to pause and open the menu. On a gamepad, press Guide, or Select and Start together.

| Menu item | What it does |
|---|---|
| **Open ROM...** | Built-in file browser for folders and `.gb`/`.gbc`/`.sgb`/`.gba` files. It lists drives on Windows. **Backspace** goes to the parent folder; type a letter to jump. |
| **Recent ROMs** | Your last 10 games |
| **Save state...** / **Load state...** | Choose a slot (1-9, plus Auto for loading), each shown with its picture and date. See [Save states](#save-states) |
| **Export state...** / **Import state...** | Copy a state to a folder, or put a `.state` file (from another computer or the phone) into a slot. See [Save states](#save-states) |
| **Link cable...** / **Online...** | Play with someone else (see below). Both take Game Boy and Game Boy Advance games; online, a GBA game links only with the same game |
| **Settings** | Hardware model, DMG palette (Green, Gray, Pocket, Light) and SGB border (these three apply to Game Boy games), GBA BIOS (optional, see below), window scale, fullscreen, volume, fast-forward speed and Auto resume |
| **Reset game** / **Quit** | Restart the game, or close AcidBoy |

The menu works with the keyboard, the mouse and any controller:
- **Mouse:** click, scroll with the wheel, and right-click to step a value back.
- **Controller:** move with the D-pad or stick. The bottom button selects and the right one goes back. Nintendo controllers swap them, to match their A/B.

### Save states

A save state keeps the whole console at one moment, so you can go back to it later. Each game has nine slots and an
auto slot. **F5** saves into the current slot and **F8** loads it; **F6** and **F7** choose the slot. The menu's
**Save state...** and **Load state...** list the slots with a picture and the date.

- **Auto resume** (on by default): leaving a game writes its auto slot, and opening it again offers to resume.
  `--resume` loads it without asking.
- **Where they live:** `<settings folder>/states/<sha1>/` by default, a folder per game named by its ROM's SHA-1. `StatesFolder`
  in `settings.json` moves them.
- **Battery saves:** a state includes the game's battery save, so loading an old state brings back its old save too.
  The first state loaded in a session first copies the `.sav` to `.sav.bak`.
- **Off while linked:** states can't be saved or loaded while the link cable is plugged in or during online matches.
- **Moving them:** **Export state...** copies a slot to a folder as `<game> - slot N - <date>.state`; **Import
  state...** (or dropping a `.state` file on the window) puts one into a slot. The phone shares and imports the same
  files. A state loads only for the same ROM, with the same hardware model (Game Boy) or BIOS setting (GBA).

On the phone, the pause menu has **Save state** and **Load state** (with Export on each slot and Import state), and **Settings > Emulation > Resume where you left
off** is the auto resume. See [Save states](docs/emulator/save-states.md) for the file format.

**GBA BIOS.** Game Boy Advance games start with AcidBoy's built-in BIOS, which needs no file and skips the intro.
If you have a dump of your own console's BIOS (16 KB, often `gba_bios.bin`), choose it in **Settings > GBA BIOS**
(or pass `--gba-bios <file>` for one run): GBA games then boot through it and show its intro. AcidBoy doesn't include
one. Only the size is checked; a file that is missing or the wrong size shows a message and the built-in BIOS runs.

### Video effects

All of them are optional and off by default (**Settings > Video effects...**):

| Effect | What it does |
|---|---|
| Filter: Scanlines | Dark gaps between pixel rows, like a CRT TV |
| Filter: LCD grid | Thin gaps around every pixel, like the Game Boy's LCD |
| Filter: CRT | Curved screen, scanlines, RGB aperture mask and vignette |
| Filter: Smooth | Bilinear smoothing instead of sharp pixels |
| Effect strength | Intensity of scanlines / grid / CRT (10-100%) |
| Frame blending | Mixes consecutive frames like the slow original LCD; fixes games that flicker sprites for transparency |
| Color correction | Softer colors like the real Game Boy Color or Game Boy Advance screen, matched to the game's console (color games only; the GBA's comes from libretro's `gba-color`) |

- Filters run in a GLSL 3.30 shader. If your GPU can't compile it, the picture is simply drawn without the filter.
- Line effects fade out below 3x scale, where they would only cause aliasing.

**Where settings live:** `settings.json` in `%APPDATA%\AcidBoy` (Windows),
`~/Library/Application Support/AcidBoy` (macOS) or `~/.config/AcidBoy` (Linux). Command-line
options override them for that run only, until you change the same setting in the menu.

## Link cable

Choose **Link cable...** in the main menu to connect two games for trading, battles and versus modes. Game Boy games
link with Game Boy games, and Game Boy Advance games with Game Boy Advance games (Multiplayer and Normal modes, two
players): a second game for the other console is refused, and loading one unplugs the cable.

**Two games in this window**
- Pick a second ROM, and both games run side by side.
- Player 1 (the keyboard and player-1 controllers) plays the outlined game. **F2** switches sides, and a player-2 controller plays the other game.
- You hear the game you control.
- You can link a game with itself, for example to trade between two saves. The second save is kept in `<rom>.2.sav`.

**Over the network**
1. One player chooses **Host network game**. It uses TCP port 5738 by default, and the menu shows this PC's addresses.
2. The other player chooses **Find games on this network...** and picks the host, or **Join network game...** and types the host's address: `192.168.1.5`, `name:port` or `[ipv6]:port`.
3. Allow AcidBoy through the firewall when asked. Over the internet, the host must forward the port.

**Fast and classic links.** When both players run the same game, Game Boy or Game Boy Advance (the exact same ROM),
the network link is **fast**: each side runs both games and only button presses travel, a couple of frames ahead. Network delay
then costs a little input lag instead of speed, so Pokémon Emerald's Cable Club runs at full speed over Wi-Fi. Other
links (Pokémon Red with Blue, say) are **classic**: every transfer waits for the network. The link status shows "Fast link,
input delay N frames" or "Classic link". **Link cable → Network link: Classic only** (Settings → Link cable on the
phone) turns fast links off; a link is fast only when both sides allow it.

The mobile app links too, from **Pause → Link cable**: two games on one phone (split screen), Wi-Fi with a phone
or a computer, or Bluetooth with another phone (GBA games: the same game on both phones), Android and iPhone alike. See [Mobile app](docs/emulator/mobile-app.md#link-cable).
It plays online too, from **Pause → Online**: sign in, meet players in a channel or private room and challenge them
([Mobile app › AcidBoy Online](docs/emulator/mobile-app.md#acidboy-online)).

<details>
<summary><b>How network sync works</b></summary>

Linked games run on their own clocks, like two Game Boys, until both use the cable (Pokémon's Cable Club,
a Tetris match). Then they run in **lockstep**: each side reports how far it has emulated and never runs more
than half a frame ahead of the other (**Network sync: LAN**), so games see the same timing as with a real
cable. Latency therefore slows both games down. **Network sync: Internet** allows four frames of drift,
which keeps high-latency links playable. Use it over Wi-Fi too: a Wi-Fi round trip is longer than half a frame.
Phones always use it, and both sides run with the looser of the two settings.

Link transfers are timestamped, and a listening game never runs ahead of its partner, so link protocols
stay correct at any drift. See [Link cable](docs/emulator/link-cable.md) for details.

When one side stops, the other side says why:
- "X is in the menu";
- "X paused the game";
- "X is not responding" (the link closes after 20 s of silence).

A permanent indicator in the bottom-right corner shows the link state. Fast forward is off while linked.

</details>

## AcidBoy Online

Choose **Online...** in the main menu to find other players without swapping IP addresses or forwarding
ports. Anyone can run an AcidBoy server, so the emulator has none built in: add the ones you play on
under **Online > Servers**, each with its own sign-in (or use `--server` for one run). The emulator
checks that an address is an AcidBoy server of the same online version before adding it. To run
your own, see [Running your own server](docs/server/self-hosting.md).

| | |
|---|---|
| **Sign in** | With GitHub, Discord or Google. AcidBoy opens your browser, and you come back signed in. The sign-in is remembered (encrypted with DPAPI on Windows) until you choose **Sign out**. |
| **Channels** | Public lobbies such as "General", "Pokémon Gen 1" or "Pokémon Gen 3" (Emerald). They show who is there and which game each player has loaded. |
| **Chat** | Press **T** to chat over the game, which keeps running with its buttons released. See the details below. |
| **Private rooms** | Only for players with the room's 6-character invite code, plus a password if the room has one. Friends can be invited directly. |
| **Challenges** | Challenge anyone in your channel or room, or any online friend. When they accept, your link cables connect through the server's relay, with **Internet** sync. Challenges and invites pop up in the top-right corner, even mid-game. Press **Y** to accept or **N** to decline. |
| **Game Boy Advance games** | They link online only with the same game (the exact same ROM). You can't challenge a player with another game, and such a challenge to you is declined with the reason. The link is always a fast link: both sides run both games and only button presses travel. The input delay (1 to 12 frames) comes from the slowest of ten round trips, and the corner shows it. Pokémon Emerald reports results; other GBA games have no results, match scores or leaderboards yet. |
| **Friends** | Search players by name, send and accept requests, and see who is online or linked. |
| **Match history** | Who you linked with, the games, the duration and how the session ended, with a W/L/D badge and the score. Open a match to see every round, battle and trade. |
| **Records and leaderboards** | **My records** shows your wins, losses and draws in each game. **Leaderboards** ranks players per game by verified match wins. |

**Chat details:**
- **Enter** sends, and the line stays open.
- **Enter** on an empty line, or **Esc**, returns to the game.
- **PgUp/PgDn** or the mouse wheel scroll the history.
- When the chat is closed, new messages show briefly in the bottom-left corner with an unread count.
- Joins and leaves appear as notices. Accents and Greek/Cyrillic letters display using a system font.

### Win detection

While two players are linked, AcidBoy watches the game's memory and reports each round, set and trade.

- **Both emulators report what they saw.** A result only counts (it is *verified*) when both reports match.
- **A set result decides the match at once.** Otherwise, the player with more verified round wins at the end of the match wins.

| Game | What is detected |
|---|---|
| Tetris | Each 2-player round (win, loss or draw) and the set (first to 5 wins) |
| Dr. Mario | Each 2-player round (win, loss or draw) and the match (first to 3 wins) |
| Pokémon Red, Blue, Yellow (English) | Link battle winners with both lead Pokémon, and trades (by name) |
| Pokémon Gold, Silver, Crystal (English) | Link battle winners with both lead Pokémon, and trades (by name) |
| Pokémon Emerald (English) | Link battle winners (single and double) with both lead Pokémon, and trades (by name) |

The trackers use addresses from public disassemblies: kaspermeerts/tetris (**Tetris**),
gbbolt/drmario-gbbolt (**Dr. Mario**) and pret (**Pokémon**).

<details>
<summary><b>Help add more games</b></summary>

More PvP games can be added one at a time:
- puzzle games: Tetris DX, Yoshi, Yoshi's Cookie, Kirby's Star Stacker, Tetris Attack, Pokémon Puzzle Challenge, Puyo Puyo;
- sports games: Tennis, Golf, Baseball, Mario Tennis, Mario Golf, F-1 Race;
- others: Wario Blast, Super Mario Bros. Deluxe, the Pokémon Trading Card Game, Dragon Warrior Monsters.

The admin dashboard lists the most-played linked games that have no tracker yet. To find where a new
game keeps its state:
1. Run a Debug build and press **F9** at two moments, for example mid-round and on the "you win" screen. Each press writes a RAM dump to `<settings folder>/ram-dumps`.
2. Run `acidboy --ram-diff a.ram b.ram` to list the bytes that changed.

See [Win detection](docs/emulator/win-detection.md) for the full guide.

</details>

## Running the server

To host a server for your friends or community, follow [Running your own server](docs/server/self-hosting.md):
a Docker image (`ghcr.io/tavobarrientos/acidboy-server`) with PostgreSQL and Caddy for automatic HTTPS
(`deploy/docker`), or self-contained release archives with a systemd unit (`deploy/systemd`). Players
can sign in with a username and password, so no OAuth app is needed.

For development, the server (`src/server/AcidBoy.Server`) is ASP.NET Core with PostgreSQL:

```sh
dotnet run --project src/server/AcidBoy.AppHost            # .NET Aspire: PostgreSQL + server on :5280 + dashboard
dotnet run --project src/AcidBoy.Desktop -c Release -- --server http://localhost:5280
```

The Aspire AppHost needs Docker. It starts PostgreSQL, runs the server once the database is up (it
applies migrations), and opens the Aspire dashboard with logs, traces, metrics and links to the server
and its `/admin` dashboard. Without Aspire, `docker compose -f src/server/docker-compose.yml up -d`
starts PostgreSQL and `dotnet run --project src/server/AcidBoy.Server` the server.

> [!NOTE]
> In Development, the server enables **Sign in with Developer** (a name, no password), so you can test without OAuth apps.

<details>
<summary><b>Real sign-in and configuration</b></summary>

Register an OAuth app with each provider, using the callback
`https://<your server>/auth/callback/github` (or `discord`, `google`). Then put the credentials in
user secrets or environment variables, never in `appsettings.json`:

```sh
cd src/server/AcidBoy.Server
dotnet user-secrets set "Auth:Providers:github:ClientId" "..."
dotnet user-secrets set "Auth:Providers:github:ClientSecret" "..."
dotnet user-secrets set "Auth:SigningKey" "<base64 of 32 random bytes>"   # required outside Development
```

| Setting | Meaning |
|---|---|
| `ConnectionStrings:AcidBoy` | PostgreSQL connection string |
| `Auth:SigningKey` | Base64 key (32+ bytes) that signs access tokens and relay tickets |
| `Auth:EnableDevLogin` | Allow the name-only developer sign-in (Development only) |
| `Auth:Passwords:Enabled` / `Registration` | Username and password accounts; `Open` or `Closed` registration |
| `Server:Name` / `Server:Motd` | How the server introduces itself in the emulator (`/info`) |
| `ReverseProxy:KnownProxies` / `KnownNetworks` / `TrustAll` | Which proxies' `X-Forwarded-*` headers to trust |
| `DataProtection:KeysPath` | Keep the admin cookie and OAuth keys across restarts |
| `Auth:Providers:<github/discord/google>` | OAuth `ClientId` / `ClientSecret`; providers without both are hidden |
| `Relay:WaitForPartner` / `Relay:IdleTimeout` | How long the relay waits for the second player / for any traffic |
| `Database:MigrateOnStartup` | Apply EF Core migrations at startup (default on) |

Put the server behind HTTPS. A reverse proxy is fine; `X-Forwarded-*` headers are honored from
this machine and from the proxies in `ReverseProxy`. `/health` reports the server and its database.

Lobby state (who is in which channel, chat, rooms and challenges) lives in memory, so run a single
instance. Accounts, friendships, matches and results are stored in PostgreSQL.

More in the [server documentation](docs/server/overview.md).

</details>

### Admin dashboard

`https://<your server>/admin` is a web dashboard for staff only. Its pages:

- **Overview:** players online, live links, and charts for matches, sign-ups, how matches ended and the top games. It also shows win-detection coverage and the popular games that still have no tracker.
- **Live:** channels and rooms with their players, and the links being relayed.
- **Players:** search players and open their profiles, with each player's W/L record per game.
- **Matches:** filter by player, game, outcome and date. Each match page shows:
  - both players with their ROM fingerprints;
  - a timeline, including who ended the link;
  - the winner and score;
  - every result, with both players' reports side by side when they disagree.
- **Leaderboards:** the top players in each game.
- **Chat:** recent messages in every channel and room.
- **Channels** and **Roles** (Admins only).
- **Audit log:** every staff action.

<details>
<summary><b>Roles, moderation and security</b></summary>

| | Moderator | Admin |
|---|---|---|
| Live view, stats, players, chat | ✓ | ✓ |
| Kick from a lobby, mute or ban players (timed or permanent) | ✓ | ✓ |
| Moderate other staff | | ✓ (Admins must be demoted first) |
| Create, edit, reorder and delete channels | | ✓ |
| Grant and remove roles | | ✓ |
| Audit log | own actions | everyone's |

**How a punished player is affected:**
- **Banned:** signed out everywhere at once, any relayed link ends, and signing in is refused with the reason until the ban expires.
- **Muted:** can't chat.
- **Kicked:** leaves their channel or room.

In each case the player sees the reason in the emulator.

**Security:**
- **Staff sign in with GitHub only.** The developer name-only sign-in never opens the dashboard.
- **The dashboard has its own cookie**, limited to `/admin`, `HttpOnly`, `SameSite=Strict` and valid for 8 hours. Game tokens are never accepted there.
- **Roles are checked against the database on every request and every action**, so removing someone's role takes effect at once.
- **Changes are protected and logged:** they require the dashboard's anti-forgery token, are rate-limited per staff member, and are written to the audit log.

</details>

<details>
<summary><b>Setting up the dashboard</b></summary>

With password accounts, set `Admin:Bootstrap:0` to `local:<username>`, create that account in the
emulator and sign in to `/admin` with it. With GitHub:

1. Create a GitHub OAuth app (GitHub > Settings > Developer settings > OAuth Apps). Use
   `http://localhost:5280/auth/callback/github` as the callback for local testing, or
   `https://<your server>/auth/callback/github` in production.
2. Configure the server, including the first Admin. That's your numeric GitHub user id; see
   `gh api user --jq .id` or `https://api.github.com/users/<name>`:

   ```sh
   cd src/server/AcidBoy.Server
   dotnet user-secrets set "Auth:Providers:github:ClientId" "<client id>"
   dotnet user-secrets set "Auth:Providers:github:ClientSecret" "<client secret>"
   dotnet user-secrets set "Admin:Bootstrap:0" "github:<your numeric GitHub id>"
   ```

3. Open `/admin` and sign in with GitHub. Bootstrap identities are always Admins. Add more staff
   from **Roles**; they must have signed in once, either in AcidBoy or on the dashboard.

**Styling:** the dashboard uses Tailwind CSS v4.
- The build downloads the standalone Tailwind CLI (pinned version and SHA-256) into `obj/tailwind/` and compiles `Admin/Styles/admin.css`. No Node or CDN is needed.
- Offline, build with `-p:AcidBoySkipTailwind=true` to keep the last generated CSS.

See the [admin dashboard documentation](docs/admin/dashboard.md).

</details>

## Command line

```
acidboy [rom] [--model dmg|mgb|cgb|agb|sgb|sgb2] [--dmg] [--no-border] [--gray] [--gba-bios file] [--scale n]
        [--fullscreen | --windowed] [--filter none|scanlines|lcd|crt|smooth] [--mute] [--load-state file | --resume]
        [--link-local rom2 | --link-host [port] | --link-join host[:port]] [--server url]
acidboy --ram-diff a.ram b.ram
acidboy rom --headless [--seconds n] [--screenshot out.png] [--wav out.wav] [--load-state file] [--save-state file]
acidboy rom --benchmark [--seconds n] [--wav out.wav]
```

Headless mode runs without a window and prints serial output, which is how most test ROMs report
results. It stops early when a Blargg test prints `Passed`/`Failed` or a Mooneye test hits its
success signature. `--benchmark` runs headless for the whole time and reports the emulation speed (frames per
second, times real time and garbage collections). `--wav` records a headless run's sound as a 16-bit stereo WAV
and prints its peak, RMS and clipped samples. Headless runs don't read or write `.sav` files.

Game Boy Advance ROMs run the same way, windowed or headless. Headless, a jsmolka `gba-tests` ROM stops at its end and
prints `jsmolka: passed` or `jsmolka: failed test N`. See [Game Boy Advance core](docs/emulator/gba-core.md#test-roms).

`--fullscreen` and `--windowed` choose the window for one run; in SteamOS Gaming Mode the app starts fullscreen by itself.

`--gba-bios <file>` boots GBA games with that BIOS file for one run (headless runs refuse a file that isn't 16 KB).
`--load-state <file>` starts the game from a state file. `--resume` starts it from its auto slot. Headless,
`--save-state <file>` writes the state at the end of the run.
`--experimental-gba`, which older versions needed for GBA games, is still accepted and does nothing.

## For developers

<details>
<summary><b>Hardware models</b></summary>

Everything that differs between consoles lives in one shared abstraction,
`AcidBoy.GB.Hardware.HardwareModel`. Components never ask "is this a Game Boy Color?"; they ask
the model for a capability:

| Member | Meaning |
|---|---|
| `Features` | `HardwareFeatures` flags: `ColorPalettes`, `TileAttributes`, `CgbPriority`, `DoubleSpeed`, `VramDma`, `FastSerial`, `SuperGameBoy` |
| `WorkRamBanks` / `VideoRamBanks` | Banked memory sizes (enables SVBK / VBK) |
| `GetPostBootRegisters(header)` / `PostBootDivider` | State the boot ROM leaves behind (no boot ROM image needed) |
| `ClockRate` | Master clock (the original SGB runs ~2.4% fast) |
| `CanRun(header)` | Whether a game is compatible (CGB-only games need color hardware) |

Built-in, shared singletons:

| Model | Name | Notes |
|---|---|---|
| `HardwareModel.Dmg` | Game Boy | Default for monochrome games |
| `HardwareModel.Mgb` | Game Boy Pocket | DMG with A = 0xFF at boot |
| `HardwareModel.Cgb` | Game Boy Color | Default for color-aware games |
| `HardwareModel.Agb` | Game Boy Advance | CGB with B bit 0 set at boot (games use it to detect a GBA) |
| `HardwareModel.Sgb` | Super Game Boy | Default for SGB-enhanced games; 4.295 MHz SNES-derived clock |
| `HardwareModel.Sgb2` | Super Game Boy 2 | SGB with A = 0xFF at boot and the standard clock |

```csharp
var gb = new GameBoy(cartridge);                                              // auto: CGB or DMG
var gba = new GameBoy(cartridge, new GameBoyOptions { Model = HardwareModel.Agb });
```

To add a model, derive from `HardwareModel` (or extend `DmgModel` / `CgbModel` and override only
what differs). `Validate()` rejects inconsistent combinations, such as `TileAttributes` with a
single VRAM bank.

</details>

<details>
<summary><b>Super Game Boy</b></summary>

The SGB subsystem (`AcidBoy.GB.Sgb`) attaches to the joypad register and the PPU:

- `SgbPacketReceiver` decodes command packets from P1 writes (reset pulse, 128 bits, stop bit).
- `SuperGameBoy` executes the commands: PAL01/23/03/12, PAL_SET/PAL_TRN, ATTR_BLK/LIN/DIV/CHR,
  ATTR_TRN/ATTR_SET, MASK_EN, MLT_REQ, CHR_TRN and PCT_TRN. VRAM transfers read the next
  displayed frame, as on hardware.
- The PPU exposes the monochrome output shades (`Ppu.ShadeFrame`), which are colorized per 8x8
  cell and, with the border on, framed in a 256x224 picture with the screen at (48, 40).
  `GameBoy.FrameWidth`/`FrameHeight` report the current output size.

Commands are only honored when the cartridge header enables SGB functions (0x146 = 0x03 and
0x14B = 0x33), like the real SGB BIOS. Other games still get the default SGB palette.

Some features are not emulated:
- SNES-side features (SGB sound effects, SNES code upload, OBJ_TRN) are ignored.
- The built-in SGB border artwork is not included, so games that never upload a border show a plain backdrop.

</details>

<details>
<summary><b>Project layout</b></summary>

```
src/AcidBoy.Core       The facade (no dependencies): IEmulatorCore, EmulatorFactory, IEmulator, IGameMedia, Button,
                       EmulatorOptions and capability interfaces; apps reach every emulator core through it
src/AcidBoy.GB         Game Boy core (platform independent; depends only on the facade): GameBoyCore, GameBoy
  Cpu.cs Bus.cs Ppu.cs Timer.cs Joypad.cs Serial.cs Interrupts.cs GameBoy.cs
  Audio/               APU and channels
  Hardware/            HardwareModel abstraction and the DMG / MGB / CGB / AGB / SGB / SGB2 models
  Sgb/                 Super Game Boy packets, commands, colorization and border
  Link/                Link cable interface and the in-process LocalLink
  Cartridges/          Header parsing, ROM-only / MBC1 / MBC3 (+ RealTimeClock) / MBC5 mappers
src/AcidBoy.GBA        Game Boy Advance core (depends only on the facade): GbaCore, GameBoyAdvance,
                       GbaCartridge, GbaBus (memory map, waitstates), Scheduler, IoRegisters, InterruptController,
                       Timers, Dma, Keypad, Lcd (timing)
  Cpu/                 ARM7TDMI: ARM and Thumb decode tables, shifter and ALU
  Bios/                HLE BIOS image and SWIs (decompression included), BIOS math, real-BIOS loading
  Video/               Ppu: video registers, background and sprite renderers, compositor (windows, effects)
  Saves/               Save chips: SRAM, flash (64/128 KB), EEPROM
  Audio/               Psg (the four Game Boy channels), DirectSound (FIFOs A and B), GbaAudio (the mixer)
  Cartridge/           Gpio (the game pak's I/O port) and Rtc (the Seiko real-time clock)
src/AcidBoy.Client     Shared by the desktop and mobile apps: Emulators.Default (the factory with the Game Boy and GBA cores),
                       EmulatorSession (ROM + .sav), GameLibrary, GbaBiosFile (the optional GBA BIOS),
                       EmulatorHost (emulation thread paced by audio, link cable), AudioRingBuffer, FrameBlender, DmgPalettes
  Link/                NetworkLink (lockstep link cable over any stream), LinkStepping, LinkDiscovery (LAN search),
                       PacketStream (a stream over Bluetooth LE packets)
  Skins/               Mobile skin packs: SkinParser (skin.json), SkinPack (safe unzip), SkinStore, SkinPlacement, SkinChoice
src/AcidBoy.Online.Client  AcidBoy Online for both apps: OnlineClient (sign-in, lobby hub, REST, relay), OAuthRequest (PKCE),
                       MatchResults, Games/ (result trackers: Tetris, Dr. Mario, Pokémon)
src/AcidBoy.Mobile     Android and iOS app (.NET MAUI + SkiaSharp): library, play, link, settings and skins pages, touch controls,
                       online pages, Game/Link/ (LinkManager, IBleLink), Game/Online/ (OnlineService, WebAuthBrowser,
                       OnlineMatch), Game/Skins/ (SkinManager, LoadedSkin),
                       Resources/Raw/Skins/ (built-in skins), Platforms/ (audio, controllers and Bluetooth LE per platform)
src/AcidBoy.Desktop    Raylib frontend: DesktopApp (window, input, pacing), AudioOutput, Settings,
                       headless runner (Program)
  Assets/              App icon (window icon and Windows .exe icon)
  Video/               Shader filters (VideoEffects), GameView
  Online/              AcidBoy Online menus, chat overlay, browser sign-in over a loopback port, DPAPI tokens
    Games/             RAM dumps (for writing result trackers)
  Input/               Controllers: SDL3 and Raylib backends, InputManager (players, bindings, rumble),
                       mapping recorder for unrecognized controllers
  Ui/                  Menu toolkit (MenuScreen, UiInput), file browser, controls, controllers and
                       controller setup screens
src/server
  AcidBoy.Online.Contracts  DTOs and hub method names shared by the server and the emulator
  AcidBoy.Server       ASP.NET Core server: auth (JWT + refresh tokens, OAuth), SignalR lobby hub,
                       WebSocket link relay, EF Core / PostgreSQL (Data/Migrations)
    Admin/             Staff dashboard: Blazor Server components, Tailwind CSS v4 styles, AdminService
  AcidBoy.AppHost      .NET Aspire AppHost: PostgreSQL, the server and the Aspire dashboard for development
  AcidBoy.ServiceDefaults  OpenTelemetry and service discovery for the server
  docker-compose.yml   Development database (without Aspire)
  Dockerfile           Server image (built from the repository root)
deploy/                Self-hosting: docker/ (compose with PostgreSQL and Caddy, .env.example), systemd/
docs/                  User and developer documentation
public/                Logo, README banners, screenshots and the GitHub social preview
site/                  Website: landing page and these docs (Astro + Starlight; docs/ is copied in at build time)
packaging/             Release packaging: macos/Info.plist (AcidBoy.app), linux/ (AppImage AppRun and .desktop)
tools/                 make_builtin_skins.py: draws the mobile app's built-in skins (Python + Pillow)
.github/workflows/      pages.yml: builds site/ and deploys it to GitHub Pages on pushes to main
                       tests.yml: on pull requests, runs the Game Boy core, GBA core, client, desktop and/or server tests for the code changed
                       mobile.yml: builds the mobile app (Android APK artifact, iOS for the simulator)
                       server.yml: server image to GHCR (amd64 + arm64) and release archives
                       release.yml: run by hand with a version; builds every app and the server, tags vX.Y.Z,
                       publishes the GitHub release with notes (scripts/release-notes.sh)
tests/AcidBoy.Tests    xUnit tests, in GB/, GBA/, Client/ and Desktop/ (hardware models, SGB, MBC1/MBC3/MBC5 banking, RTC, CPU, settings, frame blending, input, link cable, online client,
                       sessions, game library, skin packs and the emulation thread shared with the mobile app)
tests/AcidBoy.Server.Tests  Server integration tests (in-memory server + PostgreSQL in Docker via Testcontainers;
                       skipped without Docker). Set ACIDBOY_SERVER_URL to also test a running server over real sockets.
```

To add a mapper, subclass `Cartridge` and register its cartridge type codes in `Cartridge.Load`.
Override `RequiresTick`/`Tick` for hardware that runs on its own clock and
`ExportSaveData`/`ImportSaveData` for battery state beyond plain RAM.

</details>

See [Development](docs/development.md) for building, testing and contributing.

## Known limitations

- Mode 3 has a fixed length (no sprite or scroll penalties), so effects that depend on exact mid-scanline timing may be slightly off.
- There is no CGB compatibility mode. Monochrome games on the CGB/AGB models use the CGB-mode feature set instead of the boot ROM's colorization. Run them on `dmg` or `mgb` (the default).
- There is no MBC1 multicart (MBC1M) detection yet.
- Game Boy Advance games link two players in Multiplayer and Normal modes. They have no UART or JOY Bus transfers, no MultiBoot (single-cartridge play) and no 3-4 player link yet. Two copies of the same game link in fast mode, at full speed with a few frames of input lag. Different games (Ruby with Emerald, for example) link only on a LAN or Wi-Fi, in classic mode: each Multiplayer word waits for a round trip, so Pokémon's Cable Club runs at full speed on a fast LAN (round trips of about 2 ms) and slows down a lot over Wi-Fi. Over Bluetooth and AcidBoy Online, GBA games need the same game on both sides.
- AcidBoy Online records results, scores and leaderboards for only one Game Boy Advance game so far: Pokémon Emerald (English).
- The link cable transfers whole words (a byte on the Game Boy); the bits are not clocked individually.
- Network play needs both sides to use the same AcidBoy version and games for the same console.
- Online trade and battle results are reported by the players' emulators. They are informational, not tamper-proof. Only the English Pokémon releases are recognized.
- The online lobby keeps its live state in one server process. It does not scale out to several instances yet.
- MBC2, MMM01, HuC1/HuC3, MBC6/MBC7 and the Pocket Camera are not supported.
- The mobile app's AcidBoy Online has no chat, friends, match history or leaderboards yet, and browser sign-in from a phone needs a server newer than 1.0.0. The app has no button remapping or save import/export yet, and the iOS release is unsigned: install it with a sideloading tool (AltStore, Sideloadly) or build and sign it on your own Mac.
- The Android app needs a 64-bit phone (arm64); the APK has no 32-bit code.
- On iPhone, finding Wi-Fi players needs a multicast entitlement Apple grants on request; without it, join by address. iOS suspends apps in the background, so a phone link closes about 20 s after leaving the app.

## Documentation

| | |
|---|---|
| [Getting started](docs/getting-started.md) | Install, run your first game, play online |
| [Core](docs/emulator/core.md) | How the emulator works inside: the facade and the Game Boy core |
| [Game Boy Advance core](docs/emulator/gba-core.md) | The GBA core: ARM7TDMI CPU, bus, BIOS, system, video, sound, save files, the cartridge clock, test ROMs and games |
| [Desktop app](docs/emulator/desktop-app.md) | Menus, input, video and audio |
| [Mobile app](docs/emulator/mobile-app.md) | Android and iOS: installing, touch controls, controllers, link cable, saves |
| [Mobile skins](docs/emulator/mobile-skins.md) | Choosing and importing play-screen skins, and the skin pack format |
| [Link cable](docs/emulator/link-cable.md) / [Online client](docs/emulator/online-client.md) | Playing together |
| [Win detection](docs/emulator/win-detection.md) | Trackers and adding new games |
| [Game server](docs/server/overview.md) | Running and configuring the server |
| [Admin dashboard](docs/admin/dashboard.md) | Staff tools and moderation |
| [Development](docs/development.md) / [Troubleshooting](docs/troubleshooting.md) | Contributing and fixing problems |

## Legal

AcidBoy is not affiliated with or endorsed by Nintendo. Game Boy, Game Boy Color and Super Game Boy
are trademarks of Nintendo. AcidBoy does not include any games or boot ROMs; use only games you own.

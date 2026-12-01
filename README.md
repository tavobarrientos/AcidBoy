# AcidBoy

A Game Boy / Game Boy Color emulator written in C# (.NET 10). Runs on Windows, macOS and Linux.

**Full documentation is in [`docs/`](docs/README.md):**
- [getting started](docs/getting-started.md);
- the emulator: [core](docs/emulator/core.md), [desktop app](docs/emulator/desktop-app.md),
  [link cable](docs/emulator/link-cable.md), [online client](docs/emulator/online-client.md) and
  [win detection](docs/emulator/win-detection.md);
- the [game server](docs/server/overview.md);
- the [admin dashboard](docs/admin/dashboard.md);
- [development](docs/development.md) and [troubleshooting](docs/troubleshooting.md).

## Status

| Component | Notes |
|---|---|
| CPU (SM83) | All opcodes; M-cycle accurate memory timing; HALT bug, EI delay, illegal-opcode lockup |
| PPU | Scanline renderer with per-dot mode/STAT timing; window, sprites, DMG + CGB priority rules |
| CGB | VRAM/WRAM banking, color palettes, BG attributes, HDMA (general + HBlank), double speed |
| SGB | Command packets, palettes and per-cell attributes, VRAM transfers, 256x224 border, MASK_EN, 2-4 player multi-tap |
| APU | 2 square channels (one with sweep), wave, noise; stereo panning; high-pass output filter |
| Timer, Joypad, Serial (link cable: local and network), OAM DMA | Yes |
| AcidBoy Online | Accounts (GitHub / Discord / Google sign-in), public channels, private rooms, chat, friends, challenges, link cable relayed through the server, match history with Pokémon trade and battle results |
| Admin dashboard | Web dashboard at `/admin` for staff (GitHub sign-in): live view, stats, players, chat, kick/mute/ban, channels, roles, audit log |
| Cartridges | **ROM ONLY**, **MBC1**, **MBC3** (incl. real-time clock and MBC30's 4 MiB ROMs) and **MBC5** (incl. rumble). RAM banking and battery saves for all. Other mappers are rejected with a clear error. |

Verified with: Blargg `cpu_instrs`, `instr_timing`, `mem_timing`, `halt_bug`; `dmg-acid2` and `cgb-acid2`;
Mooneye `emulator-only/mbc5/*` (all ROM sizes) and `emulator-only/mbc1/*` (except the MBC1M multicart test).

### Save files

Battery-backed RAM is saved next to the ROM as `<rom>.sav`. For MBC3 cartridges with a clock, the
RTC state is appended in the common 48-byte VBA-M/BGB footer format, so saves are interchangeable
with those emulators. The clock runs with emulated time (it pauses and fast-forwards with the game)
and, when a save is loaded, catches up on the real time that passed since it was written.

Rumble cartridges (MBC5 types 0x1C-0x1E) vibrate player 1's controllers (can be turned off in Settings > Controllers).

## Hardware models

Everything that differs between consoles lives in one shared abstraction,
`AcidBoy.Core.Hardware.HardwareModel`. Components never ask "is this a Game Boy Color?"; they ask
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

### Super Game Boy

The SGB subsystem (`AcidBoy.Core.Sgb`) attaches to the joypad register and the PPU:

- `SgbPacketReceiver` decodes command packets from P1 writes (reset pulse, 128 bits, stop bit).
- `SuperGameBoy` executes the commands: PAL01/23/03/12, PAL_SET/PAL_TRN, ATTR_BLK/LIN/DIV/CHR,
  ATTR_TRN/ATTR_SET, MASK_EN, MLT_REQ, CHR_TRN and PCT_TRN. VRAM transfers read the next
  displayed frame, as on hardware.
- The PPU exposes the monochrome output shades (`Ppu.ShadeFrame`), which are colorized per 8x8
  cell and, with the border on, framed in a 256x224 picture with the screen at (48, 40).
  `GameBoy.FrameWidth`/`FrameHeight` report the current output size.

Commands are only honored when the cartridge header enables SGB functions (0x146 = 0x03 and
0x14B = 0x33), like the real SGB BIOS. Other games still get the default SGB palette. SNES-side
features (SGB sound effects, SNES code upload, OBJ_TRN) are ignored, and the built-in SGB border
artwork is not included: games that never upload a border show a plain backdrop.

To add a model, derive from `HardwareModel` (or extend `DmgModel` / `CgbModel` and override only
what differs). `Validate()` rejects inconsistent combinations, such as `TileAttributes` with a
single VRAM bank.

## Build and run

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- path/to/game.gb
```

You can also start it with no arguments: the menu opens so you can browse for a ROM, or drag a
ROM onto the window.

## Menu and settings

Press **Esc** or **F1** (gamepad: Guide, or Select+Start together) to pause and open the menu:

- **Open ROM...** (also **Ctrl+O**): built-in file browser. Folders and `.gb`/`.gbc`/`.sgb` files,
  drive list on Windows, **Backspace** for the parent folder, type a letter to jump.
- **Recent ROMs**: the last 10 games.
- **Reset game**, **Settings**, **Quit** (also **Ctrl+Q**).

**Settings:** hardware model, DMG palette (Green, Gray, Pocket, Light), SGB border, window scale,
fullscreen, volume and fast-forward speed. **Video effects...** (all optional, off by default):

| Effect | What it does |
|---|---|
| Filter: Scanlines | Dark gaps between pixel rows, like a CRT TV |
| Filter: LCD grid | Thin gaps around every pixel, like the Game Boy's LCD |
| Filter: CRT | Curved screen, scanlines, RGB aperture mask and vignette |
| Filter: Smooth | Bilinear smoothing instead of sharp pixels |
| Effect strength | Intensity of scanlines / grid / CRT (10-100%) |
| Frame blending | Mixes consecutive frames like the slow original LCD; fixes games that flicker sprites for transparency |
| GBC color correction | Softer, warmer colors like the real Game Boy Color screen (color games only) |

Filters run in a GLSL 3.30 shader; if a GPU can't compile it, the picture is simply drawn unfiltered.
Line effects fade out below 3x scale, where they would only cause aliasing. **Controls...** remaps every action
(Enter, then press a key or a controller button; Delete clears). The menu works with keyboard, mouse (click, wheel,
right-click to step a value back) and any controller (D-pad/stick; the bottom button selects and the right one goes
back, or the other way round on Nintendo controllers, matching their A/B).

Settings are saved to `settings.json` in `%APPDATA%\AcidBoy` (Windows),
`~/Library/Application Support/AcidBoy` (macOS) or `~/.config/AcidBoy` (Linux). Command-line
options override them for that run only, until you change the same setting in the menu.

### Standalone builds

The frontend uses [Raylib-cs](https://github.com/ChrisDill/Raylib-cs) for the window, graphics and audio and
[SDL3](https://github.com/ppy/SDL3-CS) for controllers; both packages ship native libraries for every target:

```sh
dotnet publish src/AcidBoy.Desktop -c Release -r win-x64     --self-contained
dotnet publish src/AcidBoy.Desktop -c Release -r linux-x64   --self-contained
dotnet publish src/AcidBoy.Desktop -c Release -r osx-arm64   --self-contained   # or osx-x64
```

## Controls

Default keys (all remappable in Settings > Controls):

| Game Boy | Keyboard | Gamepad |
|---|---|---|
| D-pad | Arrow keys | D-pad / left stick |
| A | X | Right face button (Xbox B, Circle, Switch A) |
| B | Z | Bottom or left face button (Xbox A/X, Cross/Square, Switch B/Y) |
| Start | Enter | Start / Menu / Options / + |
| Select | Backspace or Right Shift | Back / View / Share / - |
| Fast forward (hold) | Tab | Right shoulder or trigger |

Gamepad bindings are by button **position**, so the defaults mirror the Game Boy's A-right/B-left
layout on every controller (and match the printed letters on Nintendo pads). Settings > Controls >
**Swap gamepad A and B** puts A on the bottom button instead. Hold **Tab** to fast forward. Other keys:
**P** pause, **R** reset, **B** toggle the SGB border, **F11** fullscreen, **T** online chat, **Esc** menu.

### Controllers

Controllers are read through SDL3, which has its own drivers for Xbox, PlayStation 4/5 (USB and
Bluetooth), the Switch Pro Controller and Joy-Cons (two Joy-Cons act as one controller; a single one
works held sideways), and recognizes thousands more (8BitDo, GameSir, ...) from its built-in database.
Controllers can be plugged in and out at any time. Settings > **Controllers...** shows them and:

- assigns each controller to player 1-4 (the keyboard is always player 1; players 2-4 are only used
  by Super Game Boy multi-player games). New controllers take the first free player, and each
  controller is remembered, so it gets the same player next time. Switch and PS5 controllers show
  their player number on their LEDs; Enter vibrates a controller to identify it;
- sets the stick/trigger sensitivity and turns rumble on or off;
- **sets up unrecognized controllers**: press each button when asked (Space skips a missing button).
  "Remap a controller..." does the same for a recognized controller with wrong buttons. The result is
  saved as an SDL mapping in `gamecontrollerdb.txt` next to `settings.json`; you can also paste lines
  from the community [SDL_GameControllerDB](https://github.com/mdqinc/SDL_GameControllerDB) there.

If SDL3 cannot be loaded, AcidBoy falls back to Raylib's basic gamepad support (no rumble, no LEDs,
no setup screen). With Steam running, Steam Input may take over a controller; disable it for AcidBoy if
buttons behave oddly.

## Link cable

Main menu > **Link cable...** connects two games for trading, battles and versus modes:

- **Two games in this window**: pick a second ROM and both run side by side. Player 1 (keyboard and
  player-1 controllers) plays the outlined game; **F2** switches sides, and a player-2 controller plays
  the other one. You hear the game you control. Linking a game with itself (e.g. to trade between two
  saves) keeps the second save in `<rom>.2.sav`.
- **Over the network**: one player chooses **Host network game** (TCP port 5738 by default; the menu
  shows this PC's addresses), the other **Join network game...** and types the host's address
  (`192.168.1.5`, `name:port`, `[ipv6]:port`). Allow AcidBoy through the firewall when asked; over the
  internet the host must forward the port.

Network play runs in **lockstep**: each side reports how far it has emulated and never runs more than
half a frame ahead of the other (**Network sync: LAN**), so games see the same timing as with a real
cable. Latency therefore slows both games down; **Network sync: Internet** allows four frames of drift,
which keeps high-latency links playable. Link transfers are timestamped and a listening game never
runs ahead of its partner, so link protocols stay correct at any drift (see
[Link cable](docs/emulator/link-cable.md)). When a side stops, the other says why:
- "X is in the menu";
- "X paused the game";
- "X is not responding" (after 20 s of silence the link closes).

A permanent indicator in the bottom-right corner shows the link state. Fast forward is off while linked.

## AcidBoy Online

Main menu > **Online...** lets players find each other without swapping IP addresses or forwarding
ports. It needs an AcidBoy server (see [Running the server](#running-the-server)); the default is
`http://localhost:5280`, changeable under **Online > Server** or with `--server` for one run.

- **Sign in** with GitHub, Discord or Google: AcidBoy opens your browser, and you come back signed in.
  The sign-in is remembered (encrypted with DPAPI on Windows) until you choose **Sign out**.
- **Channels** are public lobbies ("General", "Pokémon Gen 1", ...). They show who is there and
  which game each player has loaded.
- **Chat**: press **T** (rebindable) to open the chat over the game. The game keeps running while you
  type, with its buttons released. **Enter** sends and the line stays open; Enter on an empty line or
  **Esc** returns to the game. **PgUp/PgDn** or the mouse wheel scroll the history. Joins and leaves
  appear as notices. When the chat is closed, new messages show briefly in the bottom-left corner
  with an unread count. Accents and Greek/Cyrillic letters display using a system font.
- **Private rooms** are only for players with the room's 6-character invite code, plus a password if
  the room has one. Friends can be invited directly.
- **Challenge** another player in your channel or room (or any online friend). When they accept, both
  link cables connect through the server's relay, using the same lockstep as network play with
  **Internet** sync. Challenges and room invites pop up in the top-right corner, even mid-game.
  Press **Y** to accept or **N** to decline, or answer from **Online** in the menu.
- **Friends**: search players by name, send and accept requests, see who is online or linked.
- **Match history** lists who you linked with, the games, the duration and how the session ended,
  with a W/L/D badge and the score when a winner was detected. Open a match to see every round,
  battle and trade, and who ended the link.
- **My records** shows your wins, losses and draws in each game. **Leaderboards** ranks players per
  game by verified match wins.

#### Win detection

While two players are linked, AcidBoy watches the game's memory and reports each round, set and
trade. Both emulators report what they saw, and a result only counts (*verified*) when both reports
match. A set result decides the match at once. Otherwise the player with more verified round wins
when the match ends is the winner.

| Game | What is detected |
|---|---|
| Tetris | Each 2-player round (win, loss or draw) and the set (first to 5 wins) |
| Dr. Mario | Each 2-player round (win, loss or draw) and the match (first to 3 wins) |
| Pokémon Red, Blue, Yellow (English) | Link battle winners with both lead Pokémon, and trades (by name) |
| Pokémon Gold, Silver, Crystal (English) | Link battle winners with both lead Pokémon, and trades (by name) |

The trackers use addresses from public disassemblies:
- **Tetris:** kaspermeerts/tetris.
- **Dr. Mario:** gbbolt/drmario-gbbolt.
- **Pokémon:** pret.

More PvP games can be added one at a time:
- puzzle games: Tetris DX, Yoshi, Yoshi's Cookie, Kirby's Star Stacker, Tetris Attack, Pokémon Puzzle Challenge, Puyo Puyo;
- sports games: Tennis, Golf, Baseball, Mario Tennis, Mario Golf, F-1 Race;
- others: Wario Blast, Super Mario Bros. Deluxe, the Pokémon Trading Card Game, Dragon Warrior Monsters.

The admin dashboard lists the most-played linked games that have no tracker yet. To find where a new
game keeps its state:
1. Run a Debug build and press **F9** at two moments, for example mid-round and on the "you win" screen. Each press writes a RAM dump to `<settings folder>/ram-dumps`.
2. Run `acidboy --ram-diff a.ram b.ram` to list the bytes that changed.

### Running the server

The server (`src/server/AcidBoy.Server`) is ASP.NET Core with PostgreSQL:

```sh
docker compose -f src/server/docker-compose.yml up -d     # PostgreSQL for development
dotnet run --project src/server/AcidBoy.Server             # http://localhost:5280, applies migrations
dotnet run --project src/AcidBoy.Desktop -c Release -- --server http://localhost:5280
```

In Development the server enables **Sign in with Developer** (a name, no password) so you can test
without OAuth apps. For real sign-in, register an OAuth app with each provider using the callback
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
| `Auth:Providers:<github/discord/google>` | OAuth `ClientId` / `ClientSecret`; providers without both are hidden |
| `Relay:WaitForPartner` / `Relay:IdleTimeout` | How long the relay waits for the second player / for any traffic |
| `Database:MigrateOnStartup` | Apply EF Core migrations at startup (default on) |

Put the server behind HTTPS (a reverse proxy is fine; `X-Forwarded-*` headers are honored). Lobby
state (who is in which channel, chat, rooms and challenges) lives in memory, so run a single
instance. Accounts, friendships, matches and results are stored in PostgreSQL.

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

**Setup:**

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
   from **Roles**; they must have signed in with GitHub once, either in AcidBoy or on the dashboard.

**Styling:** the dashboard uses Tailwind CSS v4.
- The build downloads the standalone Tailwind CLI (pinned version and SHA-256) into `obj/tailwind/` and compiles `Admin/Styles/admin.css`. No Node or CDN is needed.
- Offline, build with `-p:AcidBoySkipTailwind=true` to keep the last generated CSS.

## Command line

```
acidboy [rom] [--model dmg|mgb|cgb|agb|sgb|sgb2] [--dmg] [--no-border] [--gray] [--scale n]
        [--filter none|scanlines|lcd|crt|smooth] [--mute]
        [--link-local rom2 | --link-host [port] | --link-join host[:port]] [--server url]
acidboy --ram-diff a.ram b.ram
acidboy rom --headless [--seconds n] [--screenshot out.png]
```

Headless mode runs without a window and prints serial output, which is how most test ROMs report
results. It stops early when a Blargg test prints `Passed`/`Failed` or a Mooneye test hits its
success signature.

## Layout

```
src/AcidBoy.Core       Platform-independent emulator (no dependencies)
  Cpu.cs Bus.cs Ppu.cs Timer.cs Joypad.cs Serial.cs Interrupts.cs GameBoy.cs
  Audio/               APU and channels
  Hardware/            HardwareModel abstraction and the DMG / MGB / CGB / AGB / SGB / SGB2 models
  Sgb/                 Super Game Boy packets, commands, colorization and border
  Link/                Link cable interface and the in-process LocalLink
  Cartridges/          Header parsing, ROM-only / MBC1 / MBC3 (+ RealTimeClock) / MBC5 mappers
src/AcidBoy.Desktop    Raylib frontend: DesktopApp (window, input, pacing), AudioOutput, Settings,
                       headless runner (Program)
  Video/               Shader filters (VideoEffects), frame blending (FrameBlender), GameView
  Link/                NetworkLink: link cable over TCP or the online relay, with lockstep sync
  Online/              AcidBoy Online client: sign-in (OAuth loopback + PKCE), lobby hub, menus
    Games/             Result trackers (Tetris, Dr. Mario, Pokémon), Pokémon names, RAM dumps
  Input/               Controllers: SDL3 and Raylib backends, InputManager (players, bindings, rumble),
                       mapping recorder for unrecognized controllers
  Ui/                  Menu toolkit (MenuScreen, UiInput), file browser, controls, controllers and
                       controller setup screens
src/server
  AcidBoy.Online.Contracts  DTOs and hub method names shared by the server and the emulator
  AcidBoy.Server       ASP.NET Core server: auth (JWT + refresh tokens, OAuth), SignalR lobby hub,
                       WebSocket link relay, EF Core / PostgreSQL (Data/Migrations)
    Admin/             Staff dashboard: Blazor Server components, Tailwind CSS v4 styles, AdminService
  docker-compose.yml   Development database
tests/AcidBoy.Tests    xUnit tests (hardware models, SGB, MBC1/MBC3/MBC5 banking, RTC, CPU, settings, frame blending, input, link cable, online client)
tests/AcidBoy.Server.Tests  Server integration tests (in-memory server + PostgreSQL in Docker via Testcontainers;
                       skipped without Docker). Set ACIDBOY_SERVER_URL to also test a running server over real sockets.
```

To add a mapper, subclass `Cartridge` and register its cartridge type codes in `Cartridge.Load`.
Override `RequiresTick`/`Tick` for hardware that runs on its own clock and
`ExportSaveData`/`ImportSaveData` for battery state beyond plain RAM.

## Known limitations

- Fixed-length mode 3 (no sprite/scroll penalties), so effects that depend on exact mid-scanline timing may be slightly off.
- No CGB compatibility mode: monochrome games on the CGB/AGB models use the CGB-mode feature set rather than the boot ROM's colorization. Run them on `dmg` or `mgb` (the default).
- No save states or MBC1 multicart (MBC1M) detection yet.
- The link cable transfers whole bytes (the 8 bits are not clocked individually), and network play needs both sides to use the same AcidBoy version (link protocol 3).
- Online trade/battle results are reported by the players' emulators, so they are informational rather than tamper-proof. Only the English Pokémon releases are recognized.
- The online lobby keeps its live state in one server process; it does not scale out to several instances yet.
- MBC2, MMM01, HuC1/HuC3, MBC6/MBC7 and the Pocket Camera are not supported.

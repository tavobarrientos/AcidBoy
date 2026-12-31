# Mobile app

AcidBoy for Android and iOS is a .NET MAUI app (`src/AcidBoy.Mobile`) built on the same emulator core as the
desktop app. Add your games, play with touch controls or a controller, keep battery saves on the phone, and link
games for trades and battles: two games on one phone, over Wi-Fi with another phone or a computer, or over
Bluetooth with another phone, or with anyone through an AcidBoy Online server.

## Installing

| Platform | How |
|---|---|
| Android 8.0 or newer, 64-bit (arm64, or an x86-64 emulator) | Download `AcidBoy-<version>-android.apk` (about 60 MB) from the [releases](https://github.com/tavobarrientos/AcidBoy/releases) and open it on the phone. Android asks you to allow installing apps from that source once. Or build it yourself (below) |
| iOS 15 or newer | Download `AcidBoy-<version>-ios-unsigned.ipa` from the [releases](https://github.com/tavobarrientos/AcidBoy/releases) and install it with a sideloading tool such as [AltStore](https://altstore.io/) or [Sideloadly](https://sideloadly.io/), which signs it with your Apple ID. With a free Apple ID the app has to be refreshed every 7 days. Or build it on a Mac with Xcode and your own signing identity (below) |

Release APKs are signed with the project's release key, so each release installs over the last and keeps your
games and saves. APKs from before the first release, or from the **Mobile app** CI artifact, are signed with the
.NET SDK's debug key instead: replacing one with a release APK needs an uninstall first, which deletes the app's
games and saves, so back them up first.

**Speed.** The Android release is compiled ahead of time through LLVM, so Game Boy Advance games run at full speed
on a mid-range phone: on a Samsung Galaxy A17, Pokémon Emerald runs at about 4.5 times real time when
unthrottled, and holds the GBA's 59.7 frames per second with no sound dropouts when played normally. Game Boy games
have even more headroom. Numbers per build: [Game Boy Advance core](gba-core.md#performance).

## Adding games

Tap **Add game** and pick a `.gb`, `.gbc` or `.gba` file (Game Boy Advance ROMs up to 32 MiB). A file neither core
recognizes is refused with "Not a Game Boy or Game Boy Advance ROM". AcidBoy checks the cartridge header, then keeps its own copy
of the ROM, so the game stays in your library after the original file is moved or deleted. Adding the same
ROM twice keeps one entry. The library lists the most recently played games first.

Each game shows its box art, its name, the console it's for, the time you've played it and when you last played
it. Pauses don't count toward play time.

<img src="../../public/screenshots/mobile-library.png" alt="The library with two test ROMs: cgb-acid2 for Game Boy Color and dmg-acid2 for Game Boy, each with a picture of its screen, its console and its play time" width="260">

- **Names:** AcidBoy recognizes a game by its ROM's SHA-1 in the [No-Intro](https://no-intro.org) lists that
  [libretro-database](https://github.com/libretro/libretro-database) publishes, so a renamed file still gets its
  name. Region and revision tags are left out: "Legend of Zelda, The - Link's Awakening (USA, Europe) (Rev 2)"
  shows as "The Legend of Zelda - Link's Awakening". If a game isn't in the lists, a No-Intro style file name is
  used, and failing that the title in the cartridge header.
- **Box art:** comes from [libretro-thumbnails](https://github.com/libretro-thumbnails). A game without box art
  shows the screen as it was when you last left it, or a GB/GBC/GBA tile until you've played it.
- **Downloads:** there is one list per console, downloaded the first time one of its games is looked up and
  refreshed monthly. Game Boy and Game Boy Color games are looked for in both of their lists (about 1.2 MB together),
  Game Boy Advance games only in theirs, so a Game Boy player never downloads the GBA list. Each box art (a few
  hundred KB) is downloaded once. Offline, the library tries again the next time it opens. Turn this
  off in **Settings > Library > Find names and covers**: only box art requests name a game, but with it off the
  app makes no internet requests at all.

Tap **•••** next to a game to give it its own **Skin** (see [Skins](#skins)), to **Look up name and cover again** (after the
lists gain a game, or to retry box art), or to remove it. **Remove game** keeps its battery save, so adding the game again
picks up where you left off. **Remove game and its save** deletes the save for good, after asking.

The same menu moves battery saves between devices:

- **Export save** shares the game's `.sav` under the ROM's name. Put it next to the ROM to use it with the desktop app
  or another emulator.
- **Import save…** replaces the game's save with a `.sav` you pick. The file must have the size of the cartridge's
  memory, but AcidBoy can't tell which game it came from. The save it replaces is kept.
- **Restore replaced save** swaps the last replaced save back.

Importing or restoring deletes the game's Auto state, which holds the old save. Slots 1 to 9 stay, but loading one brings
back the save from that moment.

Files the emulator can't run are refused with the reason, such as an unsupported mapper (see the
[core's cartridge list](core.md)).

## Playing

| | Portrait | Landscape |
|---|---|---|
| Screen | Top half | Middle |
| D-pad or joystick | Bottom left | Left side |
| A and B | Bottom right | Right side |
| Select and Start | Under the D-pad and buttons | Bottom corners |
| L and R (Game Boy Advance games) | Top corners, under the screen | Top of each side (pause and fast-forward move below R) |

- **Touch:** several buttons can be held at once. Slide your thumb around the D-pad to change direction;
  between two arms you press both (diagonals). Touch between A and B to press both.
- **Joystick:** prefer a stick to the cross? Choose **Directions: Joystick** in the pause menu or in
  **Settings > Controls > Directions**. The knob follows your thumb and presses the direction it leans
  toward, diagonals included, with a small dead zone in the middle. Once your thumb is on the stick it keeps
  it until you lift it, even if it slides past the edge.
- **L and R** appear only in games that have them (Game Boy Advance games), on the generated layout or on a skin with
  `l`/`r` buttons such as **AcidBoy Advance**. Skins without them (Classic, Berry, older imported ones) have no touch
  L and R.
- **Fast-forward:** hold the **»** button next to pause (or a controller's right trigger, or its right shoulder in
  Game Boy games), or double-tap it to keep it on without holding (a ring shows it is locked; double-tap again or pause to stop). The game
  runs at the **Fast-forward speed** setting, 5x by default; the sound keeps its normal pitch.
- **Pause:** the round button in the top-right corner, the phone's back button, or the controller's
  home/menu button. The pause menu has **Resume**, **Reset**, **Save state**, **Load state**, **Directions** (D-pad or joystick), **Skin** (this game's), **Link cable**, **Online**, **Settings** and **Quit to library**,
  and shows the link's status.
- **Save states:** **Save state** in the pause menu lists slots 1 to 9 with a picture of the game and the date each
  was saved; tap one to save there (saving over a state asks first). **Load state** lists the same slots plus
  **Auto**, the state written when you last left the game, and asks before loading. The game carries on once it is
  done. States are off (the buttons are grayed out, with the reason) while the link cable is plugged in or during an
  online match. See [Save states](save-states.md).
- **Moving states between devices:** each filled slot has an **Export** button that opens the share sheet with the
  state file (`<game> - slot N - <date>.state`), to save it to your files or send it to a computer. **Load state**
  ends with **Import state...**: pick a `.state` file of this game, then a slot (replacing a filled one asks first);
  it shows in the list, ready to load. The desktop app reads and writes the same files. See
  [Moving states between devices](save-states.md#moving-states-between-devices).
- **Resume where you left off:** leaving a game, with **Quit to library** or by switching away from the app, saves
  its state in the Auto slot. Opening the game again asks **Resume** or **Start fresh**; Resume loads that state
  before the game starts. Switching away while another page (Settings, Skins) is open over the game, or while
  linked, writes no new Auto state. Turn it off in **Settings > Emulation**.
- **The picture** is scaled by whole numbers when that fills at least twice the game's size, so every
  pixel is the same size. The Super Game Boy border makes the picture 256x224, and Game Boy Advance games are 240x160.
- The game pauses when you leave the app, lock the phone or take a call, and waits on the pause menu when you return.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-play.png" alt="dmg-acid2 running in portrait, with the D-pad, A, B, Select and Start below the screen and fast-forward and pause above it" width="260"><br><sub>Playing</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-pause.png" alt="The pause menu of a Game Boy Advance test ROM in the AcidBoy Advance skin: Resume, Reset, Save state, Load state, Directions, Skin, Link cable, Online, Settings and Quit to library" width="260"><br><sub>Pause menu</sub></td>
  </tr>
</table>

### Skins

The table above is the app's own look, **AcidBoy**. A skin replaces it: a body around the picture, buttons drawn as
pictures and placed where the skin puts them, with a layout for portrait and one for landscape. Three come with the
app: **Classic** (a gray handheld), **Berry**, and **AcidBoy Advance** (an indigo, wide handheld with L and R
buttons and a 3:2 screen, made for Game Boy Advance games). You can import more as `.zip` files.

- **Choose one** for all games, for each console's games, or for a single game. The most specific choice wins:
  the game's (**•••** in the library, or **Skin** in the pause menu), then its console's, then **Settings > Skins > All games**.
- **Game Boy Advance games** use **AcidBoy Advance** until you pick another skin for them in **Settings > Skins >
  Game Boy Advance games**. If you had already chosen a skin for all games before this setting existed, they follow
  that one instead. Otherwise, choosing a skin for all games later doesn't take AcidBoy Advance (and its L and R
  buttons) from them. Pick **Same as all games** there to make them follow it.
- **Import** from **Settings > Skins > Import skin…**, and delete imported skins there too. A game whose skin was
  deleted goes back to the next choice.
- **Directions: Joystick** and **Button visibility** still apply. The joystick is drawn in the skin's colors.

[Mobile skins](mobile-skins.md) explains the pack format, for making your own.

### Link cable

**Pause → Link cable** opens the link page. The game stays paused there; go back to play. Game Boy and Game Boy
Advance games link, two players, each with a game for the same console: on this phone, over Wi-Fi and over
Bluetooth. Over Bluetooth, Game Boy Advance games need the same game on both phones (see
[Fast and classic links](#fast-and-classic-links)). Game Boy Advance games link in Multiplayer mode (Pokémon's
Cable Club, most two-player games) and Normal mode.

| Choice | What happens |
|---|---|
| **Two games on this phone** | Pick a second game for the same console from the library (the same one is fine: its second copy keeps its own save, `saves/<sha1>.2.sav`). The screen splits: side by side in landscape, stacked in portrait with the top half turned round for a player sitting opposite. Each half has its own buttons (L and R too in Game Boy Advance games, each pair for its own half's game); tap a picture to hear that game |
| **Host over Wi-Fi** | Waits for a player on the **Host port** (5738). The page shows this phone's address. If the other player leaves, the phone waits again, so they can rejoin |
| Found players / **Join by address** | The page lists players hosting on the same Wi-Fi (phones and computers) as it opens; tap one to join, or type an address such as `192.168.1.5` or `name:port` |
| **Host over Bluetooth** | Waits for a nearby phone, with no network needed. Like Wi-Fi, it waits again if the other player leaves |
| **Find a phone over Bluetooth** | Lists phones hosting over Bluetooth; tap one to join |
| **Disconnect** | Unplugs the cable. On the host it also stops hosting |

Android and iPhone link with each other both ways, and a phone links with the desktop app over Wi-Fi. While
linked, fast-forward is off. If the other player leaves, a message says so and the game goes on alone; a host adds
that it is still hosting.

#### Fast and classic links

When both players run the same game, Game Boy or Game Boy Advance (the exact same ROM), the link is **fast**: each
device runs both games and only button presses travel, a couple of frames ahead, so a Wi-Fi round trip costs a
little input lag instead of speed (Pokémon Emerald's Cable Club runs at full speed). Other links are **classic**:
every transfer waits for the network. The link page and the pause menu say "Fast link, input delay N frames" or
"Classic link" (a classic Game Boy link shows no mode). **Settings → Link cable → Network link: Classic only** turns fast links off, like the desktop's
setting; a link is fast only when both sides allow it. See [Link cable](link-cable.md).

Over Bluetooth and AcidBoy Online, Game Boy Advance links are always fast, whatever the setting: a classic link
would be far too slow there. So both players need the same game. With different games, the link closes and says
why. A fast link starts by sending each game's state to the other side. Over Bluetooth this takes several seconds;
the status shows how far it has come ("Starting fast link... 45%"), and so does the game screen.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-link-fast.png" alt="The top of the link page while linked: Linked with GBA Tests (online with Robin); Fast link, input delay 2 frames, with Disconnect below" width="300"><br><sub>A fast link's status</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-link-bluetooth.png" alt="The Bluetooth part of the link page for a Game Boy Advance game: a note that both phones need the same game and that starting takes several seconds, then Host over Bluetooth and Find a phone over Bluetooth" width="300"><br><sub>Bluetooth with a Game Boy Advance game</sub></td>
  </tr>
</table>

#### How linked games keep time

Two Game Boys with a cable between them run on their own: one can be on the title screen while the other walks
around town. Linked games in AcidBoy do the same, so neither slows the other down. Only when **both** games use
the cable (Pokémon's Cable Club, a Tetris match) do they run in step, a few frames apart at most. Then a banner
says why a game waits ("Misty paused the game; waiting..."), and pausing or leaving the app holds up the other
player too.

Phones always allow four frames between the games, the desktop's **Network sync: Internet**, since a Wi-Fi or
Bluetooth round trip is longer than the half frame of the LAN setting. There is no setting for it on the phone,
and a desktop on the LAN setting follows the phone. See [Lockstep](link-cable.md#lockstep).

#### Connecting

- **Same network:** both players need to be on the same local network. Searching finds hosts on the same subnet only;
  otherwise type the host's address.
- **Phone and computer:** some routers, mesh systems in particular, put phones and computers on different
  subnets and let the phone reach the computer but not the other way round. If joining a phone that hosts fails,
  let the computer host and join it from the phone.
- **Firewall:** a computer that hosts must let AcidBoy through its firewall (Windows asks the first time).
- **Speed:** build and install the app in Release (`-c Release`). A Debug build on Android runs the emulator
  without optimizations, too slowly for full speed, and the sound breaks up even without a link.

The first time, Bluetooth asks for permission: **Nearby devices** on Android 12+, location on Android 8-11 (which
those versions need to search for Bluetooth devices), and Bluetooth on iOS. iOS also asks to use the local
network. On iPhone, finding Wi-Fi players needs a permission Apple grants on request, so if the list stays
empty, join by address. iOS stops apps in the background, so a link closes after about 20 seconds away from the
app. More in [Link cable](link-cable.md).

### AcidBoy Online

Play with people anywhere through an AcidBoy Online server, as in the desktop app
([AcidBoy Online in the emulator](online-client.md)): phones and computers meet in the same lobbies.

- **Servers:** **Settings → Online** lists the servers you added. Add one by address (`acidboy.example.com`,
  `https://play.example.org`); the app checks that an AcidBoy server of the same online version answers there before
  adding it. Each server keeps its own sign-in, so switching back doesn't ask again. The one in use has a dot and an
  **In use** tag; tap a server to use it, sign out of it or remove it.
- **Signing in:** **Pause → Online** shows the server in use and its sign-in choices:
  - **Username and password**, on servers with password accounts: sign in, or create an account where the server allows it.
  - **GitHub, Discord or Google** open the sign-in page in the phone's browser, which returns to the app when you're
    done. It needs a server newer than 1.0.0; older ones accept browser sign-in from the desktop only.
  - **A name**, on development servers.

  The sign-in is kept in the Android Keystore or the iOS Keychain until you sign out.
- **Meeting players:** once signed in, join a **channel** (a public lobby) or a **private room** (create one, or join with its
  6-character invite code). The page lists the players there and the game each has open. Tap **Challenge** next to
  one.
- **Game Boy Advance games:** they link online only with the same game (the exact same ROM), as a fast link. In
  the lobby, **Challenge** is off for players with another game, and the page says why. A challenge from a player
  with another game is declined at once, with a note on your side; the other player only sees that you declined.
- **Challenges:** a challenge to you pops up wherever you are in the app. When both agree, the cable plugs into the
  server's relay, the app returns to the game, and the game runs linked as over Wi-Fi. Accepting a challenge unplugs
  any other link first.
- **Results:** in the games AcidBoy follows ([Win detection](win-detection.md)), trades, battles and versus sets are
  reported to the server and shown over the game for a few seconds. They count in the match history and the
  leaderboards. Of the Game Boy Advance games, Pokémon Emerald reports results.
- **Chat:** in a channel or room, **Chat** opens the lobby's chat. New messages also show over the game for a few
  seconds, cut to one line.
- **Friends:** tap a player in the lobby to challenge them, add them as a friend or invite them to your room. **Friends**
  finds players by name and answers requests. A friend's room invite asks whether to join; during a link it is only shown.
- **Match history and leaderboards:** each match with its results, your records, and each game's best players.
- **Your game in the lobby:** the lobby sees the game you have open while a game is open.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-online-servers.png" alt="Settings, Online servers: one server marked In use and signed in as Alex, and a box to add another by address" width="260"><br><sub>Settings → Online</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-online-sign-in.png" alt="The Online page before signing in: Sign in with GitHub, Sign in with a name, and a username and password form with Sign in and Create an account" width="260"><br><sub>Signing in</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-online-channels.png" alt="The Online page signed in: the channels General, Pokémon Gen 1, Pokémon Gen 2 and Tetris with their player counts, and a private room to create or join by invite code" width="260"><br><sub>Channels and private rooms</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-online-lobby.png" alt="The General channel: Alex, marked You, and two other players, Robin and Sam, each with the game they have open and a Challenge button" width="260"><br><sub>A channel</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-online-challenge.png" alt="A Link challenge prompt: Robin wants to link with you, with Decline and Accept" width="260"><br><sub>A challenge</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-online-linked.png" alt="The game after accepting, with a Linking with Robin banner above the screen" width="260"><br><sub>Linked through the server</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-online-lobby-gba.png" alt="The General channel with a Game Boy Advance test ROM open: Robin has the same game and a Challenge button; Jo has another game and a dimmed Challenge button, and a note says Game Boy Advance games link online only with the same game" width="260"><br><sub>Game Boy Advance games in a channel</sub></td>
  </tr>
</table>

Servers must use `https`:
Android and iOS block plain `http` to the internet. For testing against a server on your own network, build with
`-p:AcidBoyCleartext=true` (see [Development](../development.md#mobile-app)).

### Controllers

Bluetooth and USB controllers work on both platforms (on iOS: the controllers Apple's GameController
framework supports, such as Xbox, PlayStation, Switch Pro and MFi). Buttons map **by position**, as in the
desktop app. These are the defaults:

| Button | Controller |
|---|---|
| D-pad | D-pad or left stick |
| A | Right face button (Xbox B, Circle, Switch A) |
| B | Bottom or left face button (Xbox A/X, Cross/Square, Switch B/Y) |
| Start | Start / Menu / Options / + |
| Select | Back / View / Share / - |
| L (Game Boy Advance games) | Left shoulder (LB, L1, L) |
| R (Game Boy Advance games) | Right shoulder (RB, R1, R) |
| Fast-forward (hold) | Right trigger (RT, R2, ZR), and the right shoulder in Game Boy games |
| Pause | Home / Guide, where the system lets the app have it |

In Game Boy games the shoulders work as on the desktop: the right one fast-forwards and the left one does nothing in
the game. In Game Boy Advance games they are L and R, and only the right trigger fast-forwards. `PlayPage` sets
`Gamepads.ShouldersAreButtons` from the running game; the platform code reports which inputs are held, by position, and
`GamepadMapper` decides what they press.

**Settings > Controls > Controller buttons** changes what each button does. Tap an action, then press the button for it;
an action can have several. Fast-forward can share a button with L or R: games that have L and R get those, and the others
fast-forward. The menu (home) button always opens the pause menu. The same buttons apply to every controller.
**Restore default buttons** goes back to the table above.

While a controller is connected the touch buttons are hidden and the picture gets bigger (with two games on one
phone, once two controllers are connected; controllers take player 1 and 2 in the order they are first used). Turn that off with
**Settings > Controls > Hide with a controller**.

Rumble cartridges (MBC5 with rumble) vibrate the phone, unless **Rumble** is off. **Stick sensitivity** sets how
far the stick or trigger must move to count as pressed.

## Settings

Open **Settings** from the library (top right) or from the pause menu during a game. It opens on eight categories: **Emulation**, **Picture**, **Sound**, **Controls**, **Skins**, **Library**, **Link
cable** and **Online**. Each shows its current values and opens a page with its settings. They match the desktop app's settings,
apart from those a phone doesn't need (window size, fullscreen, remapping keys and buttons), and
have the same defaults. Skins and Library have settings the desktop lacks, since the desktop has no touch controls
and no game library.

| Page | Setting | What it does | Default |
|---|---|---|---|
| Emulation | Hardware model | For Game Boy games: Auto, or a console: DMG, MGB, CGB, AGB ("Game Boy Color games on a GBA", not GBA emulation), SGB or SGB2. Auto picks the Game Boy Color for color games, the Super Game Boy for SGB-enhanced games, and the original Game Boy otherwise. Applies when a game starts or is reset | Auto |
| Emulation | Game Boy colors | Green, Gray, Pocket or Light, for original Game Boy games | Green |
| Emulation | SGB border | The Super Game Boy frame around the screen. Switches at once | On |
| Emulation | Fast-forward speed | 2x to 10x | 5x |
| Emulation | Resume where you left off | Leaving a game saves its state in the Auto slot, and opening it again offers to resume from there (see [Playing](#playing)) | On |
| Emulation | GBA BIOS (optional) | **Choose** a Game Boy Advance BIOS file you own (any name, exactly 16 KB): it is copied into the app's storage, and GBA games then boot through it and show its intro. **Clear** goes back to the built-in BIOS, which needs no file. A file of the wrong size is refused and the BIOS in use stays; if the copy can't be used later, the game runs with the built-in BIOS and the app says so once. Applies when a GBA game starts or is reset. AcidBoy includes no BIOS | Built-in |
| Picture | Filter | None, Scanlines, LCD grid, CRT or Smooth (bilinear), the same effects as the desktop | None |
| Picture | Effect strength | How strong scanlines, the LCD grid and the CRT look are | 60% |
| Picture | Frame blending | Blends each frame with the last, like the slow original LCD. Fixes games that flicker sprites | Off |
| Picture | Color correction | Softer colors like the Game Boy Color or Game Boy Advance screen, matching the game's console, for color games. The same formulas as the desktop ([Desktop app](desktop-app.md#settings)) | Off |
| Sound | Sound / Volume | Sound on or off, and its volume. On iOS the silent switch also mutes the game | On, 100% |
| Controls | Directions | The D-pad cross or a joystick for directions. Also switches from the pause menu | D-pad |
| Controls | Vibrate on press | A short tick when a touch button goes down | On |
| Controls | Button visibility | How visible the touch buttons are | 85% |
| Controls | Hide with a controller | See [Controllers](#controllers) | On |
| Controls | Rumble | Rumble cartridges vibrate the phone | On |
| Controls | Stick sensitivity | How far a controller's stick or trigger must move to count as pressed | 50% |
| Skins | All games | The skin every game uses unless its console or the game has one (see [Skins](#skins)) | AcidBoy |
| Skins | Game Boy games / Game Boy Color games | A skin for each console's games, or **Same as all games** | Same as all games |
| Skins | Game Boy Advance games | A skin for Game Boy Advance games. Only a skin made for them has L and R buttons | AcidBoy Advance (see [Skins](#skins)) |
| Skins | Import skin… / Delete | Installs a skin from a `.zip`, or removes an imported one ([Mobile skins](mobile-skins.md#importing)) | |
| Library | Find names and covers | Look up game names and download box art (see [Adding games](#adding-games)) | On |
| Link cable | Host port | The TCP port to wait on when hosting over Wi-Fi | 5738 |
| Link cable | Network link | **Fast when possible**: two copies of the same game link in fast mode (see [Fast and classic links](#fast-and-classic-links)). **Classic only**: links on this phone's Wi-Fi are classic; Game Boy Advance links over Bluetooth and AcidBoy Online stay fast. Applies to the next link | Fast when possible |
| Online | Servers | The AcidBoy Online servers you added, and the one in use (see [AcidBoy Online](#acidboy-online)) | None |

**Restore defaults**, under the categories, puts every setting back (deleting the copy of a chosen GBA BIOS). Your
games, saves, imported skins, each game's own skin and your online servers stay.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-settings.png" alt="The Settings page: Emulation, Picture, Sound, Controls and Library cards, each with its current values" width="260"><br><sub>Settings</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-settings-picture.png" alt="The Picture page: Filter, Effect strength, Frame blending and GBC color correction" width="260"><br><sub>Picture</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-crt.png" alt="cgb-acid2 with the CRT filter: curved screen, scanlines and a vignette" width="260"><br><sub>Filter: CRT</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="../../public/screenshots/mobile-settings-link.png" alt="The Link cable settings page: Host port 5738, and Network link set to Fast when possible, with its explanation" width="260"><br><sub>Link cable</sub></td>
  </tr>
</table>

## Saves and storage

Everything stays in the app's private storage: `roms/<sha1>.gb` (or `.gbc` or `.gba`: the copy keeps
the extension of its console, and games added before the library recorded it are all `.gb`), `saves/<sha1>.sav` (and `saves/<sha1>.2.sav`
for a game's second copy on one phone), the pictures in
`covers/<sha1>.png` and `screenshots/<sha1>.png`, save states in `states/<sha1>/` (`auto.state`, `1.state` to
`9.state`; removing a game deletes them), the downloaded lists in `cache/`, imported skins in `skins/<id>/`, a chosen
GBA BIOS in `bios/gba_bios.bin` (the setting keeps only that one is chosen, and its file name), and the list of games with
their play time and their own skin in `library.json`, where `<sha1>` is the ROM's SHA-1. Saves are the same `.sav` format as the desktop app
(compatible with VBA-M and BGB, including the MBC3 clock). There is no import or export of saves in the app yet. The first state loaded while a game is open copies
its `.sav` to `saves/<sha1>.sav.bak` first, since a state brings back the battery save it was made with; removing a
game together with its save deletes the backup too.
The online servers are kept with the settings, and their sign-ins in the Android Keystore or the iOS Keychain.

A save is written at most every two seconds while the game changes it, when you pause, when the app goes to
the background and when you quit the game.

## How it works

```mermaid
flowchart TB
    subgraph App["AcidBoy.Mobile"]
        Lib["LibraryPage"]
        UI["PlayPage<br/>(UI thread)"]
        Updater["GameInfoUpdater"]
        Sink["Audio sink<br/>AudioTrack / AVAudioEngine"]
        Screen["Screen + touch controls<br/>(SkiaSharp, ScreenEffects)"]
        LinkUi["LinkPage + LinkManager"]
        Skins["SkinManager + LoadedSkin<br/>built-in packs · imported packs"]
        Ble["IBleLink<br/>Android GATT / CoreBluetooth"]
        OnlineUi["OnlinePage + OnlineService<br/>OnlineMatch"]
    end
    subgraph OnlineLib["AcidBoy.Online.Client"]
        OnlineClient["OnlineClient<br/>sign-in · lobby hub · relay"]
        Trackers["Games/<br/>result trackers"]
    end
    Server["AcidBoy Online server"]
    subgraph Client["AcidBoy.Client"]
        Library["GameLibrary<br/>roms/ · saves/ · library.json"]
        Db["GameDatabase"]
        Session["EmulatorSession<br/>(ROM + .sav)"]
        Host["EmulatorHost<br/>(emulation thread)"]
        Ring["AudioRingBuffer"]
        Net["Link/<br/>NetworkLink · LinkDiscovery · PacketStream"]
        SkinCode["Skins/<br/>SkinParser · SkinPack · SkinStore<br/>SkinPlacement · SkinChoice"]
    end
    subgraph GBCore["AcidBoy.GB (behind the AcidBoy.Core facade)"]
        GB["GameBoy"]
    end
    Web["libretro on GitHub<br/>No-Intro lists · box art"]

    Lib -- "add / open a game" --> Library
    Library -- "opens" --> Session
    Lib --> Updater --> Db -. HTTPS .-> Web
    Updater -- "names, covers" --> Library
    Lib -- "starts" --> UI
    UI -- "touch / controller<br/>buttons" --> Host
    Host -- "RunFrame()" --> Session --> GB
    Host -- "samples" --> Ring --> Sink
    Host -- "newest frame" --> UI
    UI --> Screen
    UI -- "game's skin" --> Skins
    Skins --> SkinCode
    Skins -- "layout + pictures" --> Screen
    UI -- "play time" --> Library
    UI --> LinkUi
    LinkUi -- "second game / network link" --> Host
    LinkUi --> Net
    Ble -- "PacketStream" --> Net
    Host -- "link" --> Net
    UI --> OnlineUi --> OnlineClient -. "HTTPS, WebSocket" .-> Server
    OnlineUi -- "relay link, frame hook" --> LinkUi
    OnlineUi --> Trackers
```

- **`AcidBoy.Client`** (`src/AcidBoy.Client`) holds what the desktop and mobile apps share: `EmulatorSession`
  (a ROM and its save), `GameLibrary`, `GameDatabase` (names and box art), `EmulatorHost`, `AudioRingBuffer`, `FrameBlender`, `DmgPalettes`
  the link cable (`Link/`: `NetworkLink`, `LinkStepping`, `LinkDiscovery`, `PacketStream`) and skin packs
  (`Skins/`, below).
- **Link cable:** `EmulatorHost` runs a second game interleaved with the first (`AttachPartner`), or runs with a
  `NetworkLink` (`AttachNetwork`): freely while the cable is idle, in lockstep while both games use it. It calls the
  link only on its emulation thread. Buttons are kept
  per player. `LinkManager` (in the app) opens the links, always with the 4-frame lead, and hosts again when a
  guest leaves (`HostAgain`). Online and Bluetooth links set `NetworkLink.RequireMirroring`, so GBA ones are
  mirrored or close with the reason. `OnlineGames.Problem` is the phone's copy of the desktop's same-game rule.
  Wi-Fi uses TCP, and Bluetooth uses `IBleLink`, which wraps each platform's GATT code
  in a `PacketStream`.
- **AcidBoy Online:** the desktop's `OnlineClient` and result trackers live in `AcidBoy.Online.Client`, shared by
  both apps. `OnlineService` holds one client for the app, polls it on the main thread, keeps the servers in the
  preferences and the refresh tokens in `SecureStorage`. Nothing is torn down in the background (a browser sign-in
  goes there); the lobby connection reconnects by itself, and coming back signs in again if it had to give up.
  Browser sign-in is `WebAuthBrowser`, the system's `WebAuthenticator` returning to `acidboy://auth/callback`
  (`WebAuthCallbackActivity` on Android, `CFBundleURLTypes` on iOS). On `MatchReady`, `LinkManager.StartOnline`
  plugs a `NetworkLink` over `OpenRelayAsync` into the host with a frame hook (`AttachNetwork(link, frameDone)`):
  `OnlineMatch` runs the game's tracker on the emulation thread and the play page reports what it saw.
- **`EmulatorHost`** runs the console on its own thread. With sound on, the audio device sets the pace, as on
  the desktop: the host keeps about 50 ms of sound queued and runs frames only when the queue drops below that.
  With sound off it runs at the console's 59.73 frames per second. Buttons from touch and from controllers are
  kept apart and combined, so releasing one doesn't cancel the other.
- **Save states:** `PlayPage` keeps a `SaveStateStore` for the game in `GameLibrary.StatesFolder`, and `StatesPage`
  lists its slots. `EmulatorHost.SaveStateAsync` and `LoadStateAsync` take or apply the state between frames, under
  the emulation lock, also while paused, and read and write the file off that lock. The auto state is written as the
  game is left, after the `.sav`, and loaded before the first frame when the player chooses Resume. Export copies a
  slot into `FileSystem.CacheDirectory/exported-states/` under `SaveStateStore.SuggestedName` and hands it to
  `Share.Default.RequestAsync` (MAUI Essentials adds its own `FileProvider` on Android; iOS needs no `Info.plist`
  key); Import copies the picked file into the cache, checks it with `SaveStateStore.Check`, then `Import`s it.
- **Audio:** Android streams 48 kHz float samples to an `AudioTrack`; iOS pulls them from an `AVAudioEngine`
  source node in the Ambient category.
- **Effects:** `ScreenEffects` is the desktop's video-effects shader ported to SkSL (a SkiaSharp runtime effect),
  so the filters and color correction look the same in both apps. `VideoFilter` and the hardware model choices
  (`HardwareModels`) live in `AcidBoy.Client`, shared by both.
- **Drawing:** `PlayPage` redraws a GPU-backed SkiaSharp view (`SKGLView`) when a new frame is ready, scaling the picture with
  nearest-neighbor sampling. `TouchControls` lays out and draws the buttons and turns touch points into buttons.
  It keeps a list of placed controls (D-pad, buttons, pause, fast-forward), each with a drawn area, a touch area and a
  shape. Without a skin the list is computed in code (the AcidBoy look). With one, it comes from the skin's layout for the
  orientation, scaled by `SkinPlacement`. Hit tests and drawing are the same either way, and a control without a picture
  is drawn with the vector style in the skin's colors.
- **Skins:**
  - `SkinManager` lists the skins: the default, the packs in the app package (`Resources/Raw/Skins/<id>/`) and the
    ones imported into a `SkinStore`. It also resolves a game's skin with `SkinChoice`: the game's, then its
    console's, then the global one.
  - `PlayPage` loads the skin when a game opens or a setting changes, and `LoadedSkin` decodes its pictures once on a
    worker. Nothing is drawn until the first skin is ready, so the default look doesn't flash.
  - A replaced skin is disposed on the drawing thread at its next frame, never while a frame might still use it.
  - The pack format and the parser's rules are in [Mobile skins](mobile-skins.md).

To build and run the app, see [Development › Mobile app](../development.md#mobile-app).

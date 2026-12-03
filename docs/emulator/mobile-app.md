# Mobile app

AcidBoy for Android and iOS is a .NET MAUI app (`src/AcidBoy.Mobile`) built on the same emulator core as the
desktop app. This first version is for playing alone: add your games, play with touch controls or a controller,
and keep battery saves on the phone. Link cable and AcidBoy Online are not in the mobile app yet.

## Installing

| Platform | How |
|---|---|
| Android 8.0 or newer | Download `acidboy-android` from the latest successful **Mobile app** run in the repository's Actions tab, unzip it and open `io.barrientos.acidboy-Signed.apk` on the phone. Android asks you to allow installing apps from that source once. Or build it yourself (below) |
| iOS 15 or newer | There is no download yet. Build it on a Mac with Xcode and your own signing identity (below) |

The APK is signed with the .NET SDK's debug key. That's fine for installing it yourself, but it can't be
published to a store, and a future APK signed with another key has to replace it with an uninstall first
(which deletes the app's games and saves, so back them up first).

## Adding games

Tap **Add game** and pick a `.gb` or `.gbc` file. AcidBoy checks the cartridge header, then keeps its own copy
of the ROM, so the game stays in your library after the original file is moved or deleted. Adding the same
ROM twice keeps one entry. The library lists the most recently played games first.

Each game shows its box art, its name, the console it's for, the time you've played it and when you last played
it. Pauses don't count toward play time.

- **Names:** AcidBoy recognizes a game by its ROM's SHA-1 in the [No-Intro](https://no-intro.org) lists that
  [libretro-database](https://github.com/libretro/libretro-database) publishes, so a renamed file still gets its
  name. Region and revision tags are left out: "Legend of Zelda, The - Link's Awakening (USA, Europe) (Rev 2)"
  shows as "The Legend of Zelda - Link's Awakening". If a game isn't in the lists, a No-Intro style file name is
  used, and failing that the title in the cartridge header.
- **Box art:** comes from [libretro-thumbnails](https://github.com/libretro-thumbnails). A game without box art
  shows the screen as it was when you last left it, or a GB/GBC tile until you've played it.
- **Downloads:** the two lists (about 1.2 MB) are downloaded once and refreshed monthly. Each box art (a few
  hundred KB) is downloaded once. Offline, the library tries again the next time it opens. Turn this
  off in **Settings > Library > Find names and covers**: only box art requests name a game, but with it off the
  app makes no internet requests at all.

Tap **•••** next to a game for **Look up name and cover again** (after the lists gain a game, or to retry box
art) and to remove it. **Remove game** keeps its battery save, so adding the game again
picks up where you left off. **Remove game and its save** deletes the save for good, after asking.

Files the emulator can't run are refused with the reason, such as an unsupported mapper (see the
[core's cartridge list](core.md)).

## Playing

| | Portrait | Landscape |
|---|---|---|
| Screen | Top half | Middle |
| D-pad | Bottom left | Left side |
| A and B | Bottom right | Right side |
| Select and Start | Under the D-pad and buttons | Bottom corners |

- **Touch:** several buttons can be held at once. Slide your thumb around the D-pad to change direction;
  between two arms you press both (diagonals). Touch between A and B to press both.
- **Fast-forward:** hold the **»** button next to pause (or a controller's right shoulder or trigger). The game
  runs at the **Fast-forward speed** setting, 5x by default; the sound keeps its normal pitch.
- **Pause:** the round button in the top-right corner, the phone's back button, or the controller's
  home/menu button. The pause menu has **Resume**, **Reset**, **Settings** and **Quit to library**.
- **The picture** is scaled by whole numbers when that fills at least twice the Game Boy's size, so every
  pixel is the same size. The Super Game Boy border makes the picture 256x224.
- The game pauses when you leave the app, lock the phone or take a call, and waits on the pause menu when you return.

### Controllers

Bluetooth and USB controllers work on both platforms (on iOS: the controllers Apple's GameController
framework supports, such as Xbox, PlayStation, Switch Pro and MFi). Buttons map **by position**, as in the
desktop app:

| Game Boy | Controller |
|---|---|
| D-pad | D-pad or left stick |
| A | Right face button (Xbox B, Circle, Switch A) |
| B | Bottom or left face button (Xbox A/X, Cross/Square, Switch B/Y) |
| Start | Start / Menu / Options / + |
| Select | Back / View / Share / - |
| Fast-forward (hold) | Right shoulder or right trigger (RB/RT, R1/R2, R/ZR) |
| Pause | Home / Guide, where the system lets the app have it |

While a controller is connected the touch buttons are hidden and the picture gets bigger. Turn that off with
**Settings > Hide with a controller**. Remapping buttons is not possible yet.

Rumble cartridges (MBC5 with rumble) vibrate the phone, unless **Rumble** is off. **Stick sensitivity** sets how
far the stick or trigger must move to count as pressed.

## Settings

Settings opens on five categories: **Emulation**, **Picture**, **Sound**, **Controls** and **Library**. Each shows
its current values and opens a page with its settings. They match the desktop app's settings, apart from those a
phone doesn't need (window size, fullscreen, remapping keys and buttons, link and online settings), and have the
same defaults. Library has the one setting the desktop lacks, since the desktop has no game library.

| Page | Setting | What it does | Default |
|---|---|---|---|
| Emulation | Hardware model | Auto, or a console: DMG, MGB, CGB, AGB, SGB or SGB2. Auto picks the Game Boy Color for color games, the Super Game Boy for SGB-enhanced games, and the original Game Boy otherwise. Applies when a game starts or is reset | Auto |
| Emulation | Game Boy colors | Green, Gray, Pocket or Light, for original Game Boy games | Green |
| Emulation | SGB border | The Super Game Boy frame around the screen. Switches at once | On |
| Emulation | Fast-forward speed | 2x to 10x | 5x |
| Picture | Filter | None, Scanlines, LCD grid, CRT or Smooth (bilinear), the same effects as the desktop | None |
| Picture | Effect strength | How strong scanlines, the LCD grid and the CRT look are | 60% |
| Picture | Frame blending | Blends each frame with the last, like the slow original LCD. Fixes games that flicker sprites | Off |
| Picture | GBC color correction | Softer colors like the Game Boy Color screen, for color games | Off |
| Sound | Sound / Volume | Sound on or off, and its volume. On iOS the silent switch also mutes the game | On, 100% |
| Controls | Vibrate on press | A short tick when a touch button goes down | On |
| Controls | Button visibility | How visible the touch buttons are | 85% |
| Controls | Hide with a controller | See [Controllers](#controllers) | On |
| Controls | Rumble | Rumble cartridges vibrate the phone | On |
| Controls | Stick sensitivity | How far a controller's stick or trigger must move to count as pressed | 50% |
| Library | Find names and covers | Look up game names and download box art (see [Adding games](#adding-games)) | On |

**Restore defaults**, under the categories, puts every setting back. Your games and saves stay.

## Saves and storage

Everything stays in the app's private storage: `roms/<sha1>.gb`, `saves/<sha1>.sav`, the pictures in
`covers/<sha1>.png` and `screenshots/<sha1>.png`, the downloaded lists in `cache/`, and the list of games with
their play time in `library.json`, where `<sha1>` is the ROM's SHA-1. Saves are the same `.sav` format as the desktop app
(compatible with VBA-M and BGB, including the MBC3 clock). There is no import or export of saves in the app yet.

A save is written at most every two seconds while the game changes it, when you pause, when the app goes to
the background and when you quit the game.

## How it works

```mermaid
flowchart LR
    UI["PlayPage<br/>(UI thread)"] -- "touch / controller<br/>buttons" --> Host
    Host["EmulatorHost<br/>(emulation thread)"] -- "RunFrame()" --> GB["GameBoy<br/>(AcidBoy.Core)"]
    Host -- "samples" --> Ring["AudioRingBuffer"]
    Ring --> Sink["Audio sink<br/>AudioTrack / AVAudioEngine"]
    Host -- "newest frame" --> UI
    UI -- "SkiaSharp canvas" --> Screen["Screen + touch controls"]
```

- **`AcidBoy.Client`** (`src/AcidBoy.Client`) holds what the desktop and mobile apps share: `EmulatorSession`
  (a ROM and its save), `GameLibrary`, `GameDatabase` (names and box art), `EmulatorHost`, `AudioRingBuffer`, `FrameBlender` and `DmgPalettes`.
- **`EmulatorHost`** runs the console on its own thread. With sound on, the audio device sets the pace, as on
  the desktop: the host keeps about 50 ms of sound queued and runs frames only when the queue drops below that.
  With sound off it runs at the console's 59.73 frames per second. Buttons from touch and from controllers are
  kept apart and combined, so releasing one doesn't cancel the other.
- **Audio:** Android streams 48 kHz float samples to an `AudioTrack`; iOS pulls them from an `AVAudioEngine`
  source node in the Ambient category.
- **Effects:** `ScreenEffects` is the desktop's video-effects shader ported to SkSL (a SkiaSharp runtime effect),
  so the filters and color correction look the same in both apps. `VideoFilter` and the hardware model choices
  (`HardwareModels`) live in `AcidBoy.Client`, shared by both.
- **Drawing:** `PlayPage` redraws a GPU-backed SkiaSharp view (`SKGLView`) when a new frame is ready, scaling the picture with
  nearest-neighbor sampling. `TouchControls` lays out and draws the buttons and turns touch points into buttons.

To build and run the app, see [Development › Mobile app](../development.md#mobile-app).

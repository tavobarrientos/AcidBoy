# Save states

A save state is a snapshot of the whole console at one moment: the CPU, the memory, the picture and sound hardware,
the timers, the cartridge and its battery save. Loading it puts the game back at that moment. Both apps save and load
states for Game Boy, Game Boy Color, Super Game Boy and Game Boy Advance games.

States are separate from the game's own save (the `.sav` file). The game still writes its `.sav` as usual.

## Using them

**Desktop.** F5 saves into the current slot and F8 loads it. F6 and F7 choose the previous and next slot. The main
menu has Save state and Load state, which list the slots with their pictures and dates, and Export state and Import
state ([Moving states between devices](#moving-states-between-devices)). See [Desktop app](desktop-app.md).

**Phone.** The pause menu has Save state and Load state, after Reset. Each opens a list of the slots with their
pictures and dates, with an Export button on filled slots; Load state also has Import state. Saving over a slot and
loading ask first. See [Mobile app](mobile-app.md).

**Command line.** `--load-state <file>` loads a state when the game starts. `--save-state <file>` writes one when a
headless run ends. `--resume` loads the game's auto state.

## Slots

Each game has ten slots:

| Slot | File | Written |
|---|---|---|
| Auto | `auto.state` | When you leave the game, if Auto resume is on |
| 1 to 9 | `1.state` to `9.state` | When you save a state into it |

The files live in a folder per game, named by the ROM's SHA-1 in lower-case hex:

| App | Folder |
|---|---|
| Desktop | `<settings dir>/states/<sha1>/` by default (`StatesFolder` in `settings.json` moves it) |
| Phone | `states/<sha1>/` in the app's library; removing the game deletes it |

A file is written to a `.tmp` file first and then moved over the old one, so a slot is never left half written. A
damaged file, or a state of another game, lists as an empty slot.

## Auto resume

With Auto resume on (the default), leaving a game writes its auto slot: quitting to the library or the menu, closing
the app, or the phone app going to the background. When the game opens again, the app offers to resume from there.
Start fresh boots the game as usual, from its `.sav`; the auto slot is replaced the next time you leave.

The setting is "Resume where you left off" in Settings > Emulation on the phone, and Auto resume in the desktop's
settings.

## The battery save

A state includes the battery save the game had when the state was made. Loading a state brings that back too, and the
game writes it to the `.sav` file as it normally would. So loading an old state can undo progress saved in the game
since then.

To keep that progress safe, the first state loaded in a session copies the game's `.sav` to `.sav.bak` first. Later
loads in the same session don't touch the backup. To go back, close the game and copy `.sav.bak` over `.sav`.

## The cartridge's clock

Games with a clock, such as Pokémon Crystal, catch up on the real time that passed since the state was made, as they
do when a `.sav` is loaded. Resume a game the next day and it is the next day there too. A clock the game stopped
stays stopped. Headless runs (`--headless --load-state`) restore the clock exactly as it was, so they give the same
result every time.

## When states are off

States are off while the link cable is plugged in, locally or over the network, and during AcidBoy Online matches.
Two consoles in lockstep can't jump back in time on one side only. The buttons stay visible but disabled, with the
reason shown.

## Moving states between devices

A state file works in both apps, so you can carry a game from the desktop to the phone and back. Exporting copies a
slot's file as it is; importing checks the file and puts it into a slot of the same game. Importing doesn't load the
state: load it from the slot list as usual.

**Desktop.** Main menu > **Export state...** lists the filled slots; pick one, then a folder ("Use this folder"). The
folder starts in the one you last exported to, or your Documents folder. The file is named
`<game> - slot N - yyyy-MM-dd HH.mm.state` (`auto` for the auto slot), and a message shows where it went.
**Import state...** browses for `.state` files, then asks which slot (1 to 9) to put it in, and asks before replacing
a filled slot. Dropping a `.state` file on the window does the same as Import state.

**Phone.** Each filled slot on the Save state and Load state pages has an **Export** button. It opens the share sheet,
so you can save the file to your files, a cloud drive or a chat, or send it to a computer. The Load state page has
**Import state...** at the bottom: pick the file, then a slot (replacing a filled one asks first). The slot list then
shows it.

The state loads only where it could have been made:

- **The same game:** the ROM's SHA-1 must match. A different dump or revision of the game, or a patched ROM, is
  another game. Importing refuses a state of another game straight away.
- **Game Boy games:** the same hardware model (Game Boy, Game Boy Color, Super Game Boy and so on). Set the model the
  same way on both devices, or leave both on Auto.
- **Game Boy Advance games:** the same BIOS setting. A state made with the built-in BIOS loads where the built-in BIOS
  runs; a state made with a BIOS file needs the same BIOS file on the other device.

Export is allowed while linked, since it changes nothing. Import is off while linked, like loading. Moving the battery
save (`.sav`) is separate: a state brings its own battery save with it when it loads.

## Compatibility

- A state loads only into the same game (the ROM's SHA-1 must match) on the same console family.
- The Game Boy core also checks the hardware model, and the GBA core checks the BIOS. A state made as a Game Boy Color
  doesn't load into a Super Game Boy.
- States from a newer AcidBoy are refused when their container or a chunk has a version this build doesn't know.
- States from an older AcidBoy load as long as every chunk version they use is still read.
- If a core refuses a state partway through, the app puts the console back as it was before the load (or resets the
  game if that fails), and shows why.

## File format

All numbers are little-endian.

### Container (version 1)

| Field | Type | Notes |
|---|---|---|
| Magic | 4 bytes | `ACBS` |
| Version | `uint16` | 1 |
| Console family | `byte` | `ConsoleFamily` |
| SHA-1 length | `byte` | 20 |
| ROM SHA-1 | bytes | |
| Saved at | `int64` | Unix time in milliseconds (UTC) |
| App version | string | .NET `BinaryWriter` string: 7-bit encoded length, then UTF-8 |
| Thumbnail length | `int32` | At most 4 MB |
| Thumbnail | bytes | A PNG of the game's picture at the console's own size, without an SGB border |
| State length | `int32` | The uncompressed size, at most 64 MB |
| State | bytes | The core's state, compressed with Brotli, to the end of the file |

A slot list reads only the header, up to the thumbnail, and never decompresses the state.

### The core's state

The state is a tree of chunks that the core writes through `StateWriter` and reads through `StateReader`
(`src/AcidBoy.Core`). A chunk is:

| Field | Type |
|---|---|
| Tag | 4 ASCII characters, such as `CPU ` |
| Version | `uint16` |
| Length | `uint32`, the bytes after this field |
| Content | fields and child chunks |

Each component writes its own chunk with its own fields; nothing is written by reflection. A reader looks for a chunk
by tag among its siblings and skips others, refuses a version newer than it knows, and skips any bytes at the end of a
chunk it didn't read. So a field appended to a chunk doesn't break an older reader that accepts that chunk's version.

The chunks each core writes (CPU, memory, video, sound, timers, DMA, the cartridge and so on) are listed in the
source of `GameBoy.SaveState` and `GameBoyAdvance.SaveState`.

### Rules for the cores

- A component's state lives in its own save and load code. Adding a field means adding it there and bumping that
  chunk's version.
- States are restored in place, into a console built from the same game and options. They never replay register
  writes, which could start DMA transfers or sound.
- The battery save is part of the state, and loading it marks the save dirty, so the app writes it.

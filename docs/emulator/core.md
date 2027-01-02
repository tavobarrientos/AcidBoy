# Emulator core (`AcidBoy.GB`)

The Game Boy core is the emulator itself: CPU, memory, video, sound, timer, joypad, serial port and
cartridges. It depends only on the facade (`AcidBoy.Core`, below) and has no platform code, so it runs
the same in the desktop app, the mobile app, in headless mode and in tests. Its namespace is `AcidBoy.GB`,
and its tests live in `tests/AcidBoy.Tests/GB` (namespace `AcidBoy.Tests.GB`).

## The facade (`AcidBoy.Core`)

The apps don't use the Game Boy core directly. They talk to `AcidBoy.Core`, a small project with no
dependencies that defines what any emulator core looks like, so that another console can be added as a
second core. `Emulators.Default` has the Game Boy core and, after it, the [Game Boy Advance core](gba-core.md)
(`AcidBoy.GBA`); both apps load ROMs through it.

```mermaid
flowchart BT
    GB["AcidBoy.GB<br/>GameBoyCore · GameBoy · Cartridge"] --> Core["AcidBoy.Core<br/>the facade"]
    GBA["AcidBoy.GBA<br/>GbaCore · GameBoyAdvance · GbaCartridge"] --> Core
    Client["AcidBoy.Client<br/>Emulators.Default"] --> Core
    Client --> GB
    Client --> GBA
```

| Type | Role |
|---|---|
| `IEmulatorCore` | One per console family: `Recognizes(rom)`, `Load(rom, time)` returns an `IGameMedia`, `Create(media, options)` returns an `IEmulator`. The Game Boy's is `GameBoyCore`, which checks for the Nintendo logo at 0x104 (every real cartridge has it, so a file without it is refused) |
| `EmulatorFactory` | Built from a list of cores; `Load(rom)` gives the first core that recognizes the ROM and its media, and throws `NotSupportedException` when none does |
| `IGameMedia` | The cartridge (`Cartridge`): title, `GamePlatform`, battery save export and import, rumble, ROM extension. It outlives resets |
| `IEmulator` | The running console (`GameBoy`): frame buffer and size, `ScreenArea`, `FramesPerSecond`, `RunFrame()`, `SetButton(player, Button, down)`, `Audio`, `ColorCorrection` |
| `EmulatorOptions` | Sample rate, hardware model (`"auto"` or a model name, parsed by the Game Boy core), SGB border, and the GBA BIOS file (`GbaBiosPath`, null for the built-in one) |
| `Button` | The buttons, with the Game Boy's ordinals 0-7 plus `L` and `R` (which the Game Boy ignores) |
| `Buttons` | Counts for loops and masks: `Count` (10, every button), `GameBoyCount` (8), `For(family)` (the buttons a `ConsoleFamily` has: 8 for the Game Boy, 10 for the Game Boy Advance) and `HasShoulders(family)` (true when `For` is more than 8) |

The factory can't live next to the cores, because the cores reference the facade. So `AcidBoy.Client`
composes the default one, `Emulators.Default`, and tests can build a factory with only the cores they need:

```csharp
var (core, media) = Emulators.Default.Load("game.gb");
IEmulator emulator = core.Create(media, new EmulatorOptions());
emulator.RunFrame();
```

The apps pass every button to the core (`EmulatorHost`, `DesktopApp`, the touch controls, the automation port), and a
core ignores the ones it doesn't have. They use `Buttons.HasShoulders(emulator.Family)` where a console's buttons
change the controls: L and R take the shoulder buttons from fast-forward, and the touch L and R appear, only when it
is true.

**Capabilities** are optional interfaces a core implements or not, and the apps test for them with `is`:
`IHasMonochromePalette` (the DMG palette), `IHasBorder` (the SGB border), `IMemoryInspector`
(`Peek`, used by the automation port) and `ISaveStates` (save states, below).

**Save states** go through `ISaveStates`: `SaveState(StateWriter)` and `LoadState(StateReader)`, called between
frames. The state is a tree of chunks: a 4-character tag, a 16-bit version and a 32-bit length, then the content.
`StateReader` finds a chunk by tag, refuses a version newer than the reader knows and skips what a chunk holds past
what was read, so fields appended to a chunk don't break older readers. Every problem throws `StateException`, whose
message is for the player. The apps wrap the state in a file with a header and a thumbnail
(`AcidBoy.Client.SaveStates`); the format is in [Save states](save-states.md).

**The link cable** (`LocalLink`, `NetworkLink`, `LinkStepping`) works on any console with a link port (Core's
`ILinkPort`), both ends the same family. **What stays Game Boy-only:** the online result trackers work on the
concrete `AcidBoy.GB.GameBoy`, and the apps offer online play only for Game Boy games. So do the headless runner's
test-ROM checks (Blargg serial output, the Mooneye signature, `--gray`).

## Accuracy

| Component | Status |
|---|---|
| CPU (SM83) | All opcodes; M-cycle accurate memory timing; HALT bug, EI delay, illegal-opcode lockup |
| PPU | Scanline renderer with per-dot mode/STAT timing; window, sprites, DMG and CGB priority rules |
| CGB | VRAM/WRAM banking, color palettes, BG attributes, HDMA (general and HBlank), double speed |
| SGB | Command packets, palettes and per-cell attributes, VRAM transfers, 256x224 border, MASK_EN, 2-4 player multi-tap |
| APU | 2 square channels (one with sweep), wave, noise; stereo panning; high-pass output filter |
| Timer, joypad, serial, OAM DMA | Yes |
| Cartridges | ROM only, MBC1, MBC3 (with the real-time clock and MBC30's 4 MiB ROMs), MBC5 (with rumble) |

Verified with Blargg `cpu_instrs`, `instr_timing`, `mem_timing`, `halt_bug`; `dmg-acid2` and
`cgb-acid2`; Mooneye `emulator-only/mbc5/*` and `emulator-only/mbc1/*` (except the MBC1M multicart test).

## How time works

```mermaid
flowchart LR
    CPU["Cpu.Step()<br/>one instruction"] -- every memory access<br/>or internal delay --> Tick["Bus.Tick()<br/>one M-cycle"]
    Tick --> Timer & Serial & PPU & APU & Cart["Cartridge<br/>(if RequiresTick)"]
```

- **The CPU drives everything.** `Cpu.Step()` runs one instruction, and every memory access or
  internal delay calls `Bus.Tick()`. That advances the timer, serial port, PPU, APU and, for
  cartridges with their own clock, the cartridge, by one M-cycle. Timing is therefore exact at
  memory-access granularity.
- **Time is counted in dots** (the 4 MHz master clock; `Bus.ElapsedDots`). In CGB double speed the
  PPU and APU get 2 dots per M-cycle, while the timer and serial port follow the CPU clock.
- **Only two entry points run the emulator:** `GameBoy.RunFrame()` and `GameBoy.RunDots(n)`. Both
  return early while `Serial.WaitingForLink` is set (a network partner's byte is late; see
  [Link cable](link-cable.md)).

Used directly (as the core's tests do):

```csharp
var cartridge = Cartridge.Load("game.gb");
var gb = new GameBoy(cartridge);   // picks CGB for color games, SGB for SGB games, else DMG
gb.RunFrame();                     // 70224 dots
```

## Hardware models

Every difference between consoles goes through `Hardware.HardwareModel`. Components never ask "is
this a Game Boy Color?"; they ask the model for a capability (`Model.Supports(HardwareFeatures.X)`).

| Member | Meaning |
|---|---|
| `Features` | `ColorPalettes`, `TileAttributes`, `CgbPriority`, `DoubleSpeed`, `VramDma`, `FastSerial`, `SuperGameBoy` |
| `WorkRamBanks` / `VideoRamBanks` | Banked memory sizes (enable SVBK / VBK) |
| `GetPostBootRegisters(header)` / `PostBootDivider` | The state the boot ROM leaves behind; no boot ROM image is needed |
| `ClockRate` | Master clock (the original SGB runs about 2.4% fast) |
| `CanRun(header)` | Whether a game is compatible (CGB-only games need color hardware) |

| Model | Console | Notes |
|---|---|---|
| `HardwareModel.Dmg` | Game Boy | Default for monochrome games |
| `HardwareModel.Mgb` | Game Boy Pocket | DMG with A = 0xFF at boot |
| `HardwareModel.Cgb` | Game Boy Color | Default for color-aware games |
| `HardwareModel.Agb` | Game Boy Advance | Game Boy games on GBA hardware: CGB with B bit 0 set at boot (games use it to detect a GBA). Not GBA emulation |
| `HardwareModel.Sgb` | Super Game Boy | Default for SGB-enhanced games; 4.295 MHz SNES-derived clock |
| `HardwareModel.Sgb2` | Super Game Boy 2 | SGB with A = 0xFF at boot and the standard clock |

To add a model, derive from `HardwareModel` (or extend `DmgModel`/`CgbModel` and override what
differs). `Validate()` rejects inconsistent combinations, such as `TileAttributes` with one VRAM bank.

## Super Game Boy (`Sgb/`)

- **Packets:** `SgbPacketReceiver` decodes command packets from joypad register writes.
- **Commands:** `SuperGameBoy` runs PAL01/23/03/12, PAL_SET/PAL_TRN, ATTR_BLK/LIN/DIV/CHR, ATTR_TRN/ATTR_SET,
  MASK_EN, MLT_REQ, CHR_TRN and PCT_TRN. VRAM transfers read the next displayed frame, as on hardware.
- **Colorizing:** the PPU exposes its monochrome shades (`Ppu.ShadeFrame`), which are colorized per 8x8 cell and,
  with the border on, framed in a 256x224 picture. Use `GameBoy.FrameWidth`/`FrameHeight`, not the
  screen constants, because the output size varies.
- **Limits:**
  - Commands are honored only when the header enables SGB functions (0x146 = 0x03, 0x14B = 0x33).
  - The SNES-side features (sound effects, code upload, OBJ_TRN) and the built-in border artwork are not emulated.

## Cartridges (`Cartridges/`)

- `Cartridge.Load` reads the header (`CartridgeHeader`: title, CGB/SGB flags, type, sizes,
  version, checksums) and creates the right mapper. Unsupported mappers are rejected with a clear error.
- **Saves:** battery RAM is saved as `<rom>.sav`. MBC3's clock is appended in the common 48-byte
  VBA-M/BGB footer, so saves move between those emulators. The clock runs on emulated time and catches
  up on the real time that passed since the save was written. `GameBoy` is an `ICatchUpClock`: the apps call
  `CatchUpClock(elapsed)` after loading a save state and after the device slept, never on a linked console.
- **Rumble** (MBC5 types 0x1C-0x1E) is exposed as `Cartridge.RumbleActive`; the desktop app vibrates player 1's controllers.

## Serial port and link cable (`Serial.cs`, `Link/`)

- `GameBoy` is an `ILinkPort` (Core's link contract) through `Serial`: 8-bit `LinkWord`s, and `RunCycles` is
  `RunDots`, which stops at the first instruction boundary past the limit.
- The cable's `ILinkCable.TransferStarted` is called when the internally clocked side (the master) starts a transfer.
- The partner answers through `Serial.ReceiveFromMaster(byte)`, which returns its SB and completes
  its transfer only if it was armed with the external clock.
- The master gets the answer through `SetReply(byte)`. If it hasn't arrived when the 8 bits are done,
  `WaitingForLink` pauses the console until it does.
- `LocalLink(parent, child)` wires two consoles of the same family in one process together (any `ILinkPort`). Transfers move whole bytes; individual bits are not clocked.

The network link built on this is described in [Link cable](link-cable.md).

## Save states

`GameBoy` implements `ISaveStates`. The state includes the cartridge's battery save, and refuses a state made with
another game or hardware model.

- A component's state lives in its own save and load code. Adding a field means adding it there and bumping that
  chunk's version.
- States are restored in place, into a console built from the same game and options. They never replay IO writes,
  which could start DMA, sound or link transfers.

## Tools for watching game state

`Bus.Peek(address)` reads work RAM (any bank, plus echo RAM) and high RAM without side effects.
`Bus.SnapshotRam()` copies all of it. The [win detection](win-detection.md) trackers and the RAM dump tool use these.

## Limitations

- Fixed-length mode 3 (no sprite or scroll penalties), so effects that depend on exact mid-scanline timing may be slightly off.
- No CGB compatibility mode: monochrome games on the CGB/AGB models use the CGB feature set instead of the boot ROM's colorization.
- No MBC1 multicart (MBC1M) detection.
- MBC2, MMM01, HuC1/HuC3, MBC6/MBC7 and the Pocket Camera are not supported.

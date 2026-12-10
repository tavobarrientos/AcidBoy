# Game Boy Advance core

`src/AcidBoy.GBA` (namespace `AcidBoy.GBA`) is the Game Boy Advance core. It references only the facade
(`AcidBoy.Core`) and is platform independent, like the Game Boy core. It is being built in phases:

- **Phase 3 (done):** the ARM7TDMI CPU and the system around it: the memory map and its timing, interrupts, timers,
  DMA, the keypad, the LCD's timing and a BIOS.
- **Phase 4 (done):** the full picture (text and affine backgrounds, the bitmap modes, sprites, windows, color
  effects, mosaic) and what games need to boot: the save chips (held in memory), the remaining BIOS functions games
  call, and the sound FIFOs with their special-timing DMA.
- **Next:** audio output, save files on disk and the cartridge clock, then the apps.

The core passes jsmolka's [`gba-tests`](https://github.com/jsmolka/gba-tests) (see [Test ROMs](#test-roms)) and draws
games: Pokémon Emerald shows its copyright screen, its intro, the title screen and the start of a new game. It has no
sound and writes no save files yet, so it is **not** in `Emulators.Default`, and the apps refuse `.gba` files with "Not
a Game Boy ROM". `Emulators.WithExperimental` adds it next to the Game Boy core, and only the desktop's
`--experimental-gba` option uses that factory, for development.

## Overview

```mermaid
flowchart LR
    Core["GbaCore<br/>(IEmulatorCore)"] --> Cart["GbaCartridge<br/>(IGameMedia)"]
    Core --> GBA["GameBoyAdvance<br/>(IEmulator)"]
    GBA --> CPU["Arm7Tdmi"]
    CPU -- IArmBus --> Bus["GbaBus"]
    CPU -- ISwiHandler --> Hle["HleBios"]
    Bus --> Sched["Scheduler"]
    Bus --> Io["IoRegisters"]
    Io --- Irq["InterruptController"]
    Io --- Timers
    Io --- Dma
    Io --- Keypad
    Io --- Lcd
    Io --- Sound["DirectSound"]
    Bus --> Save["ISaveChip<br/>(SRAM, flash, EEPROM)"]
    Lcd --> Ppu
    Ppu --> Bg["BackgroundRenderer"]
    Ppu --> Obj["SpriteRenderer"]
    Ppu --> Comp["Compositor"]
    Timers -- Overflow --> Sound
    Sound -- RequestFifo --> Dma
    Timers --> Sched
    Dma --> Sched
    Lcd --> Sched
```

| Type | Role |
|---|---|
| `GbaCore` | `IEmulatorCore`. `Recognizes` checks the header: at least 0xC0 bytes, 0x96 at 0xB2 and the complement check at 0xBD (over 0xA0-0xBC). The Nintendo logo is not checked, and its bytes are not in the repository |
| `GbaCartridge` | `IGameMedia`: the title (0xA0, 12 bytes), the game code (0xAC), `.gba`, `GamePlatform.GameBoyAdvance`. ROMs over 32 MiB are refused. `SaveType` and `SaveChip` come from the ROM's save ID string ([Saves](#saves)); `HasBattery` stays false until the apps write save files |
| `GameBoyAdvance` | `IEmulator` and `IMemoryInspector`: 240x160 RGBA, 280,896 cycles a frame at 16,777,216 Hz (about 59.73 fps), `ColorCorrection.Gba`, one player. Its components are public for the tests and the headless runner: `Cpu`, `Bus`, `Bios`, `Scheduler`, `Io`, `Interrupts`, `Timers`, `Dma`, `DirectSound`, `Keypad`, `Lcd` (with its `Ppu`) |

`RunFrame` steps the CPU until the LCD enters VBlank, or until a frame's worth of cycles has passed. Audio is a silent `IAudioSource` that
makes `SampleRate / FramesPerSecond` frames of silence per frame, so the apps' audio pacing works as it does for Game
Boy games. `SetButton` feeds player 1's buttons, L and R included, into KEYINPUT.

## CPU: `Arm7Tdmi`

The ARM7TDMI (ARMv4T), with the ARM and Thumb instruction sets (`Cpu/Arm7Tdmi.Arm.cs`, `Cpu/Arm7Tdmi.Thumb.cs`, the
shifter and ALU in `Cpu/Arm7Tdmi.Alu.cs`).

- **Registers:** `R[16]` for the current mode, with banks for FIQ (r8-r14), Supervisor, Abort, IRQ and Undefined
  (r13-r14), plus CPSR and an SPSR per exception mode. Setting `Cpsr` switches the bank when the mode changes.
  `SetBankedRegister`/`GetBankedRegister` reach another mode's registers.
- **Pipeline:** the CPU holds two prefetched opcodes, so `R[15]` reads as the executing instruction + 8 in ARM and + 4
  in Thumb. `Branch(address, thumb)` flushes and refills the pipeline (one non-sequential and one sequential fetch).
- **Decoding:** two lookup tables built once, of static lambdas: 4096 ARM entries indexed by opcode bits 27-20 and
  7-4, and 1024 Thumb entries indexed by bits 15-6. ARM conditions are checked against a 16-entry table. A step
  allocates nothing.
- **Fetch timing rule:** a code fetch is sequential, except the first fetch after an instruction that accessed data
  memory or spent internal cycles (register shifts, multiplies), which is non-sequential. This matches
  NanoBoyAdvance and the SingleStepTests vectors.
- **Misaligned loads:** the CPU rotates them itself; the bus always reads the aligned unit. LDR rotates the word by 8
  bits per misaligned byte, LDRH rotates the halfword by 8, and LDRSH on an odd address loads the byte sign-extended.
- **Misaligned stores:** single STR and STRH pass the address unaligned, as it is on the address bus, and the bus
  aligns it. The 8-bit save region needs the raw address: there it picks the byte that is stored. STM, SWP and the
  loads pass aligned addresses.
- **Exceptions:** IRQ (taken when CPSR's I bit is clear and the bus's `IrqLine` is set), SWI and undefined
  instructions, with ARMv4's return addresses. Thumb 0xDExx (a conditional branch with condition 14) is undefined, as
  GBATEK says.
- **Halt:** while `Halted`, each `Step` lets time pass to the next scheduled event (`IdleUntilNextEvent`), and the
  CPU wakes when `WakeLine` (IE & IF, ignoring IME) is set.

The CPU talks to the rest of the system only through `IArmBus`:

| Member | Contract |
|---|---|
| `Read8/16/32`, `Write8/16/32` | Each takes an `Access` (`NonSequential`, `Sequential`, plus the `Code` flag for fetches). The bus charges the access's own cycles, so the CPU never counts memory time. `Write16`/`Write32` may get an unaligned address (single STR/STRH); the bus aligns it, except in the 8-bit save region |
| `Idle(cycles)` | Internal cycles: multiplies, register shifts, a load's write-back |
| `IrqLine` | IME set and IE & IF nonzero; the CPU also checks CPSR's I bit |
| `WakeLine` | IE & IF nonzero: what ends a halt |
| `IdleUntilNextEvent()` | Lets time pass to the next scheduled event while the CPU is halted |

The tests' `TestArmBus` is a flat implementation of it.

## Timing: `Scheduler`

The scheduler is the system clock: `Now` counts 16.78 MHz cycles since power-on. Nothing is ticked per cycle. The bus
calls `Advance` with each access's cost, and components schedule their next event instead:

- **One slot per `EventId`:** `LcdHBlank`, `LcdLineEnd`, `Timer0` to `Timer3` and `Dma` (`Irq` is declared but not
  used yet). Scheduling or moving an event writes its slot; the next event is found by scanning the slots, so
  nothing is allocated.
- **Lateness:** a handler gets how many cycles late it runs, so periodic events reschedule from the time they were due
  (`Now - late + period`) and don't drift.
- **Halt:** `SkipToNextEvent` jumps `Now` to the next event and runs it.

## Bus: `GbaBus`

The memory map (GBATEK "GBA Memory Map") and its timing ("GBA Memory Timings"):

| Region | Address | Size and mirroring | Cycles (16-bit / 32-bit) |
|---|---|---|---|
| BIOS | 0x00000000 | 16 KB, protected (below) | 1 / 1 |
| EWRAM | 0x02000000 | 256 KB, mirrored | 3 / 6 |
| IWRAM | 0x03000000 | 32 KB, mirrored | 1 / 1 |
| IO | 0x04000000 | 0x400 bytes of registers, through `IoRegisters` | 1 / 1 |
| Palette | 0x05000000 | 1 KB, mirrored | 1 / 2 |
| VRAM | 0x06000000 | 96 KB; 0x18000-0x1FFFF mirrors 0x10000-0x17FFF | 1 / 2 |
| OAM | 0x07000000 | 1 KB, mirrored | 1 / 1 |
| Game pak ROM | 0x08000000, 0x0A000000, 0x0C000000 | Up to 32 MB, in the three waitstate mirrors | From WAITCNT |
| EEPROM | 0x0D000000 | With an EEPROM save chip: all of 0x0D for ROMs up to 16 MB, 0x0DFFFF00 and up above that | WS2's, from WAITCNT |
| SRAM / flash | 0x0E000000 | 64 KB window, mirrored up to 0x0FFFFFFF, on an 8-bit bus; reads 0xFF and ignores writes without a chip | From WAITCNT |

- **WAITCNT** (0x204) sets the game pak's waitstates: the N (first) access of each waitstate region and its S
  (sequential) access, and SRAM's. A 32-bit ROM access costs an N and an S halfword, and a sequential access at a
  128 KB boundary costs an N access again.
- **Prefetch buffer:** approximated. With WAITCNT bit 14 on, sequential code fetches from ROM take 1 cycle, as if the
  buffer always had the next opcode ready. Exact prefetch emulation comes later.
- **Width rules:** byte writes to the palette and to BG VRAM write the byte to both halves of the halfword; byte
  writes to OBJ VRAM and OAM are ignored. Reading past the end of the ROM gives the halfword address (address / 2).
- **Open bus:** reads of unmapped memory give the last fetched opcode.
- **BIOS protection:** while the CPU runs outside the BIOS, BIOS reads give `BiosLatch`, the last opcode fetched from
  the BIOS. The HLE BIOS sets it to what the real BIOS would have left: 0xE129F000 after boot, 0xE3A02004 after a SWI
  and 0xE55EC002 (the real BIOS's word at 0x144) after an IRQ returns through the BIOS's handler.
- **`Peek`** reads a byte without side effects or time, for `IMemoryInspector` and the headless runner. It reads a
  save chip through `ISaveChip.Peek`, which never moves the flash or EEPROM state machine.

### IO registers

`IoRegisters` holds the IO area as 16-bit registers. Each component registers the halfwords it owns, with a read and
a write handler; the bus turns 8- and 32-bit accesses into 16-bit ones, a byte write passing a mask (0x00FF or 0xFF00).
Registers nobody owns read back what was last written, like plain memory. This table is where the components meet:

| Offset | Registers | Owner |
|---|---|---|
| 0x000-0x006 | DISPCNT, green swap, DISPSTAT, VCOUNT | `Lcd` |
| 0x008-0x054 | BG control, scrolling and affine registers, windows, mosaic, blending | `VideoRegisters` (the `Ppu`'s) |
| 0x082 | SOUNDCNT_H (timer select and FIFO resets of Direct Sound A and B) | `DirectSound` |
| 0x0A0-0x0A6 | FIFO_A, FIFO_B (write-only) | `DirectSound` |
| 0x0B0-0x0DE | DMA0-3 SAD, DAD (write-only), CNT_L (write-only), CNT_H | `Dma` |
| 0x100-0x10E | TM0-3 CNT_L (counter / reload) and CNT_H | `Timers` |
| 0x130, 0x132 | KEYINPUT (read-only), KEYCNT | `Keypad` |
| 0x200, 0x202, 0x208 | IE, IF (write 1 to clear), IME | `InterruptController` |
| 0x204 | WAITCNT | `GbaBus` |
| 0x300 | POSTFLG (low byte), HALTCNT (high byte) | `InterruptController` |

Everything else, such as the other sound registers (SOUNDBIAS at 0x088 included), is plain storage until the
components that use it arrive.

## BIOS: `GbaBios`

`GameBoyAdvance` builds its BIOS from `EmulatorOptions.GbaBiosPath`.

**Without a file (HLE, the default).** `GbaBios.BuildHleImage` makes a 16 KB image in code, with no Nintendo bytes:

- the exception vectors (reset jumps to 0x08000000; undefined and SWI return to the caller);
- the standard IRQ handler at 0x128, where the real one is: `stmfd sp!, {r0-r3, r12, lr}`, `mov r0, #0x04000000`,
  `add lr, pc, #0`, `ldr pc, [r0, #-4]` (the game's handler at 0x03007FFC), `ldmfd sp!, {r0-r3, r12, lr}`,
  `subs pc, lr, #4`;
- the real BIOS's word at 0x144, which a protected read after an IRQ returns.

`Boot` then puts the system in the state the BIOS leaves: System mode with IRQs enabled in CPSR, r0-r12 and the link
registers zero, SP_svc = 0x03007FE0, SP_irq = 0x03007FA0, SP_sys = 0x03007F00, POSTFLG = 1, SOUNDBIAS = 0x200, and the
CPU at 0x08000000 in ARM state. The CPU's `SwiHandler` is set to `HleBios`, which runs these SWIs in C#:

| SWI | Function | Notes |
|---|---|---|
| 0x00 | SoftReset | Clears the top 0x200 bytes of IWRAM, resets the registers, restarts at 0x08000000 (or 0x02000000 when the byte at 0x03007FFA is nonzero) |
| 0x01 | RegisterRamReset | Clears the memories and register groups r0 selects; DISPCNT becomes forced blank. The register group leaves BG2/BG3 PA and PD at 0x100 (the identity), and the sound group empties the FIFOs rather than queueing zeros |
| 0x02 | Halt | |
| 0x03 | Stop | Waits like Halt (there is no low-power state yet) |
| 0x04 | IntrWait | Sets IME, halts and reruns itself until a flag in r1 is set in the BIOS IRQ flags at 0x03007FF8, which the game's handler sets; r0 = 1 discards flags already set |
| 0x05 | VBlankIntrWait | IntrWait(1, VBlank) |
| 0x06, 0x07 | Div, DivArm | Quotient, remainder and absolute quotient. Dividing by zero gives what mGBA gives (the real BIOS hangs) |
| 0x08 | Sqrt | |
| 0x09, 0x0A | ArcTan, ArcTan2 | The BIOS's polynomial, with the r1 and r3 it leaves |
| 0x0B, 0x0C | CpuSet, CpuFastSet | Copy or fill, halfwords or words; nothing when the source is in the BIOS |
| 0x0D | GetBiosChecksum | 0xBAAE187F |
| 0x0E, 0x0F | BgAffineSet, ObjAffineSet | With the BIOS's sine table, truncated as the BIOS has it |
| 0x10 | BitUnPack | Widens 1/2/4/8-bit units to 1-32-bit ones, adding the offset to non-zero units (or all, with bit 31) |
| 0x11, 0x12 | LZ77UnComp (WRAM, VRAM) | |
| 0x13 | HuffUnComp | 4- or 8-bit data, the bitstream in words, bit 31 first |
| 0x14, 0x15 | RLUnComp (WRAM, VRAM) | |
| 0x16, 0x17, 0x18 | Diff8bitUnFilter (WRAM, VRAM), Diff16bitUnFilter | |
| 0x19 | SoundBias | Sets SOUNDBIAS's level (0x000 or 0x200) at once; the real BIOS ramps it |
| 0x1A-0x1E, 0x28, 0x29 | The BIOS sound driver | No-ops that log once: games bring their own driver |
| 0x1F | MidiKey2Freq | rate / 2^((180 - key - fine / 256) / 12), reading the rate without BIOS protection as the real one does |
| 0x25 | MultiBoot | Returns 1 (failed): there is no link cable to boot a slave over |

The decompression functions take the source and destination in r0 and r1 (BitUnPack its info in r2) and, like
CpuSet, do nothing when the source is in the BIOS. The "WRAM" variants write bytes; the "VRAM" ones write halfwords,
since byte writes to VRAM are doubled or dropped (an LZ77 copy from one byte back reads VRAM before the halfword is
written, as on hardware). Every other SWI prints a line to the error output the first time and does nothing.

**With a file (a real BIOS).** The file must be exactly 16 KB, or `GameBoyAdvance` throws `InvalidDataException`.
The image is mapped at 0, the CPU starts at 0 in Supervisor mode with IRQs and FIQs disabled, no SWI handler is
installed, and the BIOS boots the game itself. Neither app sets `GbaBiosPath` yet, so this path is reached only from
code (tests or a custom host). jsmolka's `bios.gba` has been run only with the HLE BIOS.

## System components

- **Interrupts (`InterruptController`):** IE, IF (writing 1 clears a flag), IME, POSTFLG and HALTCNT. Components call
  `Request`. A HALTCNT write raises `HaltRequested`, which halts the CPU; stop mode waits like halt.
- **Timers (`Timers`):** four timers with prescalers of 1, 64, 256 and 1024, count-up (cascade) and an IRQ on
  overflow. The reload is copied in when a timer starts. A running timer's counter is computed from the cycle it
  started at, so only overflows are scheduler events, and a count-up timer has no event of its own. The `Overflow`
  event (timer index) is the hook for the sound FIFOs.
- **DMA (`Dma`):** four channels with source and destination control (increment, decrement, fixed, increment and
  reload), 16- or 32-bit units, repeat, the immediate, VBlank and HBlank timings, an IRQ at the end, internal latches
  loaded when a channel is enabled, and priority DMA0 > 1 > 2 > 3 (a higher channel can cut in between units). Every
  unit goes through the bus, which charges its waitstates and advances time, so the CPU is stalled for the transfer.
  An immediate transfer starts 2 cycles after its enable write. Special timing feeds the sound FIFOs on DMA1 and
  DMA2 ([Sound FIFOs](#sound-fifos)); DMA3's (video capture) is still a TODO, and DMA0 has none. `LatchedCount`
  gives the unit count a channel latched when it was enabled, which the EEPROM uses.
- **Keypad (`Keypad`):** KEYINPUT is active low; `SetButton` maps the facade's buttons (Right, Left, Up, Down, A, B,
  Select, Start, L, R) to its bits. KEYCNT requests the keypad IRQ when any of (OR) or all of (AND) the selected keys
  are held.
- **LCD timing (`Lcd`):** 228 lines of 1232 cycles. The HBlank flag sets at cycle 1006 of each line (960 drawing
  cycles plus a delay) and clears at the line's end. VBlank is lines 160-226 (the flag is clear on line 227). DISPSTAT
  has the VBlank, HBlank and VCount flags and IRQ enables, and VCOUNT the current line. The HBlank DMA runs on
  visible lines only, the VBlank DMA on line 160, where the frame also ends (`FrameCompleted`).

## Video: `Ppu` (`Video/`)

`Lcd` keeps the timing and calls `Ppu.RenderLine` at each visible line's HBlank, then `Ppu.OnVBlank` at line 160. Each
line goes to the 240x160 RGBA frame (`Lcd.FrameBuffer`, BGR555 expanded to 8 bits per channel). Nothing allocates per
line or per pixel.

| Type | Role |
|---|---|
| `VideoRegisters` | 0x008-0x054, parsed: BGxCNT, scrolling, the BG2/BG3 affine parameters, WIN0/WIN1, WININ/WINOUT, MOSAIC, BLDCNT, BLDALPHA, BLDY. The affine reference points have internal copies: a write to BGxX/BGxY reloads them, VBlank reloads them (`LatchReferences`) and each drawn line adds PB and PD (`StepReferences`). PA and PD start at 0x100 |
| `BgLine`, `ObjLine` (`LayerLine.cs`) | One line of a layer: 240 BGR555 colors with bit 15 marking transparent pixels; `ObjLine` adds each pixel's priority, flags (semi-transparent) and the OBJ window mask |
| `BackgroundRenderer` | Text backgrounds (4bpp and 8bpp tiles, flips, maps of 256 or 512 pixels a side), affine backgrounds (128-1024 pixels, 8bpp, wrapping around or transparent outside, by BGxCNT bit 13), and BG2 in the bitmap modes 3, 4 (two pages of palette indexes) and 5 (two 160x128 pages), sampled through BG2's affine transform. Text tiles are decoded a row (8 pixels) at a time |
| `SpriteRenderer` | The 128 OAM entries in order: normal and affine sprites (double size), 4bpp and 8bpp, 1D and 2D tile mapping, flips, the bitmap modes' tile limit, semi-transparent and OBJ window sprites. A pixel takes the first opaque sprite with the lowest priority value. Each sprite on a line spends its share of the line's cycle budget (1210 cycles, or 954 with "H-Blank Interval Free"): its width, or 10 + 2 x its drawn width for an affine one; sprites past the budget are dropped |
| `Compositor` | Per pixel, the two top visible layers: the lowest priority wins, a lower BG number breaks ties, and a sprite beats backgrounds of its own priority; the backdrop (palette entry 0) is below everything. WIN0, WIN1 and the OBJ window (in that precedence, then the outside) choose the layers and whether the effect applies. Effects: alpha blending (EVA/EVB), brightness up and down (EVY); a semi-transparent sprite always blends with the layer below when it can |

- **Mosaic:** backgrounds repeat each block's first pixel across the line and pick the block's first line (affine and
  bitmap ones by backing the reference point up); sprites do the same within the sprite.
- **Forced blank** (DISPCNT bit 7) draws white.
- **Skipped work:** a background no window shows on a line isn't drawn (its reference point still steps), and the
  sprite pass runs only when sprites show on the line or shape the OBJ window.
- **Not emulated:** the green swap register is only stored, and DMA3's video capture isn't there.

## Saves

`GbaCartridge` finds the save type from the ID string the SDK's save library leaves in the ROM, at a word-aligned
offset (GBATEK "GBA Cart Backup IDs"), and makes the chip, an `ISaveChip` (`Saves/`):

| ID string | `SaveType` | Chip |
|---|---|---|
| `SRAM_V`, `SRAM_F_V` (FRAM) | `Sram` | `Sram`: 32 KB, mirrored through the 64 KB window |
| `FLASH_V`, `FLASH512_V` | `Flash64` | `Flash(1)`: 64 KB, identifies as Panasonic (0x1B32) |
| `FLASH1M_V` | `Flash128` | `Flash(2)`: 128 KB in two banks, identifies as Sanyo (0x1362), which Pokémon's flash library accepts |
| `EEPROM_V` | `Eeprom` | `Eeprom`: 512 bytes or 8 KB |
| None | `None` | No chip: the save region reads 0xFF |

- **SRAM and flash** sit on the 8-bit bus at 0x0E000000: 16- and 32-bit reads repeat the byte, and wider writes store
  only the byte the (unaligned) address selects. Flash takes the 0xAA/0x55 command sequence: ID mode (0x90, left with
  0xF0), chip erase (0x80, 0x10), 4 KB sector erase (0x80, 0x30), byte program (0xA0) and the bank switch (0xB0) on the
  128 KB chip. Erasing and programming finish at once; erased bytes read 0xFF.
- **EEPROM** is driven one bit per halfword through DMA3: a read request ("11", the address, "0") is followed by
  68 bits out (4 dummy bits, then 64 data bits, MSB first), and a write request ("10", the address, 64 data bits,
  "0") is ready at once (bit 0 reads 1). The address is 6 bits (512 bytes) or 14 bits (8 KB) wide; the chip learns
  which from DMA3's latched count at the first request (9 or 73 units, 17 or 81 units), or from the size of an
  imported save.
- **Saves stay in memory for now.** `ExportSaveData`/`ImportSaveData` go to the chip (in the usual `.sav` layout) and
  `SaveDirty` is the chip's `Dirty`, but `HasBattery` is false, so the apps don't write `.sav` files yet. A new
  console made from the same cartridge keeps the chip's data and drops any half-sent command.

## Sound FIFOs

`DirectSound` (`Audio/`) owns FIFO_A (0x0A0), FIFO_B (0x0A4) and SOUNDCNT_H (0x082); GBATEK "GBA Sound Channel A and
B - DMA Sound". Each FIFO queues up to 32 signed 8-bit samples, low byte first. On each overflow of the timer
SOUNDCNT_H selects for it (timer 0 or 1), a FIFO plays its oldest sample, and when 16 bytes or fewer are left it calls
`Dma.RequestFifo`: DMA1 or DMA2, enabled with special timing and aimed at that FIFO, moves four words to it, whatever
its count and word bit say, with the destination fixed. The samples go nowhere yet, but games' sound drivers, which
wait on those DMAs, keep running. The other sound registers are plain storage until there is sound output.

## What is missing

- **Audio output:** the four PSG channels and mixing Direct Sound A and B; the core outputs silence (the FIFOs and
  their DMAs run).
- **Save files on disk:** the chips work in memory, but `HasBattery` is false, so no `.sav` is written or loaded.
- **The cartridge clock (RTC):** Pokémon Ruby, Sapphire and Emerald have a GPIO real-time clock, which isn't
  emulated, so Emerald says "The internal battery has run dry" before its main menu (and the game goes on).
- **Video:** DMA3's video capture.
- **BIOS:** the apps have no setting for a BIOS file; the HLE SoundBias doesn't ramp.
- **Timing:** the game pak prefetch buffer is approximated; Stop has no low-power state; the serial port is not
  emulated.
- **Apps:** the core is not in `Emulators.Default`, so only the desktop's `--experimental-gba` loads it; the link cable
  and AcidBoy Online stay Game Boy-only.

## Test ROMs

jsmolka's [`gba-tests`](https://github.com/jsmolka/gba-tests) (MIT) are not in the repository. Download the built
ROMs (`arm/arm.gba`, `thumb/thumb.gba`, `memory/memory.gba`, `bios/bios.gba`, `nes/nes.gba`, `ppu/hello.gba`) and run
them headless with `--experimental-gba`:

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --experimental-gba --headless --seconds 10 --screenshot arm.png
```

Each ROM ends on a branch to itself (ARM 0xEAFFFFFE or Thumb 0xE7FE) with the number of the first failed test in a
register, 0 when all passed. The headless runner (`JsmolkaCheck` in the desktop project) checks after every frame;
once the CPU has sat on the same branch to itself for two frames, with no interrupt that could still be taken, it
prints `jsmolka: passed` or `jsmolka: failed test N`, runs 10 more frames so the ROM finishes drawing, and stops. The
result register is found in the ROM, from the `stmfd sp!, {r0-r12}` / `movs r12, rN` pair the tests use to print it:
r12 in most of them and r7 in `thumb.gba`. An interrupt flag that is raised but masked (IME off, or CPSR's I bit
set) doesn't block the check: `bios.gba` ends that way.

Results with the HLE BIOS:

| ROM | Result |
|---|---|
| `arm.gba` | `jsmolka: passed` |
| `thumb.gba` | `jsmolka: passed` |
| `memory.gba` | `jsmolka: passed` |
| `bios.gba` | `jsmolka: passed` |
| `nes.gba` | `jsmolka: passed` |
| `save/sram.gba`, `save/flash64.gba`, `save/flash128.gba`, `save/none.gba` | `jsmolka: passed` (each draws its result too) |
| `ppu/hello.gba` | Shows "Hello world!" in the screenshot |
| `ppu/shades.gba` | Shows 15 bands from black to bright blue (16 tiles of palette colors 0-15, each two map columns wide) |
| `ppu/stripes.gba` | Shows 8-pixel stripes alternating color 1 (0x6290) and the backdrop (0x560B) |

The `ppu` ROMs also print `jsmolka: passed`, which means nothing for a ROM that isn't a test, so check their
screenshots. `unsafe/*` hasn't been run.

### Games

Pokémon Emerald (not in the repository), run headless with `--experimental-gba`, shows the GAME FREAK screen, the
intro (the forest, the mountains, the bike scene, Groudon), the title screen and, after Start, the new
game's introduction. It stops before the main menu on the missing clock's "internal battery" message (see
[What is missing](#what-is-missing)). Two Pokémon ROM hacks on the FireRed and Emerald engines reach their title
screens too.

### Benchmark

`--benchmark` runs headless for the whole `--seconds` (it doesn't stop at a test's end) and prints the emulated
frames, the wall time, the speed against real time and the gen-0 garbage collections:

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --experimental-gba --benchmark --seconds 10
# [benchmark] 597 frames in 0.283s: 2108.8 fps, 35.31x real time, 0 gen0 GCs
```

That run took about 35 times real time on a development PC. Most of it is the ROM's final loop, so read it as an upper
bound, not a game's workload. A game is the real measure: Pokémon Emerald's intro runs at about 6 times real time on
the same kind of PC, with tile backgrounds, sprites and blending on every line:

```text
[benchmark] 1791 frames in 4.737s: 378.1 fps, 6.33x real time, 0 gen0 GCs
```

The zero collections show the step loop and the renderer allocate nothing.

### CPU vectors

The [SingleStepTests/ARM7TDMI](https://github.com/SingleStepTests/ARM7TDMI) vectors (generated from NanoBoyAdvance)
are an optional oracle for the CPU. They are not committed: download the `.json.bin` files and point
`ACIDBOY_ARM_TESTS` at their folder, and `CpuSingleStepTests` runs each vector (one instruction from a full CPU state)
and compares the registers, the pipeline, every access's address and N/S type, and the writes. Without the variable
the test is skipped. When the CPU was written, about 2.19 million vectors matched. Three cases are known differences
and skipped: write-back to R15 in loads and stores (unpredictable), LDM/STM with S and write-back to a banked base
(unpredictable) and Thumb 0xDExx (undefined here, a branch in NanoBoyAdvance).

## Tests

The core's unit tests are in `tests/AcidBoy.Tests/GBA/` (namespace `AcidBoy.Tests.GBA`):

```sh
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~AcidBoy.Tests.GBA."
```

- **CPU tests** (`Cpu*Tests`) run small programs on a flat `TestArmBus` through `CpuHarness`. `ArmAsm` encodes ARM
  and Thumb instructions (`ArmAsm.T` for Thumb), so the tests don't carry magic numbers.
- **System tests** (`BusTests`, `TimerTests`, `DmaTests`, `LcdTests`, `KeypadTests`, `IoRegistersTests`,
  `SchedulerTests`, `SoundFifoTests`) drive the components through the scheduler and the IO table without the CPU.
  `BiosTests` and `BiosDecompressionTests` run the HLE SWIs on a bus without the CPU, the latter on data compressed by
  hand. `CartridgeTests` checks the header and the save type, `SaveChipTests` the chips and `SaveBusTests` the bus
  routing and EEPROM over DMA3.
- **Video tests** (`VideoRegistersTests`, `BackgroundRendererTests`, `SpriteRendererTests`, `CompositorTests`,
  `PpuTests`) build VRAM, OAM and palette data in code and check RGBA pixels.
- **Console tests** (`GameBoyAdvanceTests`, `IntegrationBiosTests`) run whole consoles on ROMs from
  `GbaTestRoms.Create` (tested in `GbaTestRomsTests`): a valid header with no logo bytes, an entry branch at
  0x08000000, and ARM words at 0x080000C0 or Thumb halfwords at 0x080000C8 behind a two-instruction `bx` stub.

The "GBA core tests" job of `tests.yml` runs them on pull requests that change the core, its tests, the facade, the
shared test files or the build files.

## References

- [GBATEK](https://problemkaputt.de/gbatek.htm), cited by section in the code's comments.
- NanoBoyAdvance and mGBA, for behaviour GBATEK doesn't state (marked as such in the comments).

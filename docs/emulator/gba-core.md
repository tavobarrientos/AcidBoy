# Game Boy Advance core

`src/AcidBoy.GBA` (namespace `AcidBoy.GBA`) is the Game Boy Advance core. It references only the facade
(`AcidBoy.Core`) and is platform independent, like the Game Boy core. It is being built in phases:

- **Phase 3 (done):** the ARM7TDMI CPU and the system around it: the memory map and its timing, interrupts, timers,
  DMA, the keypad, the LCD's timing and a BIOS.
- **Phase 4 (done):** the full picture (text and affine backgrounds, the bitmap modes, sprites, windows, color
  effects, mosaic) and what games need to boot: the save chips (held in memory), the remaining BIOS functions games
  call, and the sound FIFOs with their special-timing DMA.
- **Phase 5 (done):** sound (the four PSG channels, Direct Sound A and B, the mixer), `.sav` files on disk, and the
  game pak's GPIO port with its real-time clock.
- **Phase 6 (done):** the default core in both apps, an optional BIOS file setting, and full speed on phones
  ([Performance](#performance)).

The core passes jsmolka's [`gba-tests`](https://github.com/jsmolka/gba-tests) (see [Test ROMs](#test-roms)) and plays
games with sound and saves: Pokémon Emerald runs from its intro through a new game to an in-game save, and CONTINUE
brings the save back ([Games](#games)). It is in `Emulators.Default`, after the Game Boy core, so both apps open
`.gba` files: the desktop from its file browser, by drag and drop or on the command line, and the mobile app from its
library. The desktop's old `--experimental-gba` option is still accepted and does nothing.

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
    Io --- Psg
    Io --- Mixer["GbaAudio<br/>(IAudioSource)"]
    Mixer --> Psg
    Mixer --> Sound
    Bus --> Save["ISaveChip<br/>(SRAM, flash, EEPROM)"]
    Bus --> Gpio["Gpio"] --> Rtc
    Lcd --> Ppu
    Ppu --> Bg["BackgroundRenderer"]
    Ppu --> Obj["SpriteRenderer"]
    Ppu --> Comp["Compositor"]
    Timers -- Overflow --> Sound
    Sound -- RequestFifo --> Dma
    Timers --> Sched
    Dma --> Sched
    Lcd --> Sched
    Mixer --> Sched
```

| Type | Role |
|---|---|
| `GbaCore` | `IEmulatorCore`. `Recognizes` checks the header: at least 0xC0 bytes, 0x96 at 0xB2 and the complement check at 0xBD (over 0xA0-0xBC). The Nintendo logo is not checked, and its bytes are not in the repository |
| `GbaCartridge` | `IGameMedia`: the title (0xA0, 12 bytes), the game code (0xAC), `.gba`, `GamePlatform.GameBoyAdvance`. ROMs over 32 MiB are refused. `SaveType` and `SaveChip` come from the ROM's save ID string ([Saves](#saves)); `HasBattery` is true when there is a chip or a clock, so the apps write `.sav` files. `HasRtc` and `Time` (the `TimeProvider` from `IEmulatorCore.Load`) are for the [clock](#gpio-and-the-real-time-clock) |
| `GameBoyAdvance` | `IEmulator` and `IMemoryInspector`: 240x160 RGBA, 280,896 cycles a frame at 16,777,216 Hz (about 59.73 fps), `ColorCorrection.Gba`, one player. Its components are public for the tests and the headless runner: `Cpu`, `Bus`, `Bios`, `Scheduler`, `Io`, `Interrupts`, `Timers`, `Dma`, `DirectSound`, `Psg`, `Sound` (the `GbaAudio` mixer), `Keypad`, `Lcd` (with its `Ppu`) |

`RunFrame` steps the CPU until the LCD enters VBlank, or until a frame's worth of cycles has passed. `Audio` is the
[mixer](#sound): about `SampleRate / FramesPerSecond` stereo frames per emulated frame, so the apps' audio pacing works
as it does for Game Boy games. `SetButton` feeds player 1's buttons, L and R included, into KEYINPUT.

## CPU: `Arm7Tdmi`

The ARM7TDMI (ARMv4T), with the ARM and Thumb instruction sets (`Cpu/Arm7Tdmi.Arm.cs`, `Cpu/Arm7Tdmi.Thumb.cs`, the
shifter and ALU in `Cpu/Arm7Tdmi.Alu.cs`).

- **Registers:** `R[16]` for the current mode, with banks for FIQ (r8-r14), Supervisor, Abort, IRQ and Undefined
  (r13-r14), plus CPSR and an SPSR per exception mode. Setting `Cpsr` switches the bank when the mode changes.
  `SetBankedRegister`/`GetBankedRegister` reach another mode's registers.
- **Pipeline:** the CPU holds two prefetched opcodes, so `R[15]` reads as the executing instruction + 8 in ARM and + 4
  in Thumb. `Branch(address, thumb)` flushes and refills the pipeline (one non-sequential and one sequential fetch).
- **Decoding:** two tables built once, of function pointers to static methods (`delegate*`): 4096 ARM entries indexed
  by opcode bits 27-20 and 7-4, and 1024 Thumb entries indexed by bits 15-6. An instruction is one lookup and one
  indirect call, with no delegate object. ARM conditions are checked against a 16-entry table. A step allocates
  nothing.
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

The tests' `TestArmBus` is a flat implementation of it. On the console, the CPU and DMA call the sealed `GbaBus`
directly (`Cpu/Arm7Tdmi.Bus.cs`) and use the interface only for other buses, so the hot path has no interface call.

## Timing: `Scheduler`

The scheduler is the system clock: `Now` counts 16.78 MHz cycles since power-on. Nothing is ticked per cycle. The bus
calls `Advance` with each access's cost, and components schedule their next event instead:

- **One slot per `EventId`:** `LcdHBlank`, `LcdLineEnd`, `Timer0` to `Timer3`, `Dma`, `AudioSample` (the mixer,
  every 512 cycles), `PsgFrame` (the PSG's 512 Hz frame sequencer), `Serial` (a serial transfer ends) and`
  `RunLimit` (the end of a `RunCycles` slice, last so the events due at the same cycle run first); `Irq` is declared
  but not used yet. Scheduling or moving an event writes its slot; the next event is found by scanning the slots (only when the next
  event moves; `Advance` itself is inlined), so nothing is allocated.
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
| GPIO port | 0x080000C4-0x080000C9 | With a [GPIO device](#gpio-and-the-real-time-clock), in the 0x08 window only | ROM's |
| EEPROM | 0x0D000000 | With an EEPROM save chip: all of 0x0D for ROMs up to 16 MB, 0x0DFFFF00 and up above that | WS2's, from WAITCNT |
| SRAM / flash | 0x0E000000 | 64 KB window, mirrored up to 0x0FFFFFFF, on an 8-bit bus; reads 0xFF and ignores writes without a chip | From WAITCNT |

- **WAITCNT** (0x204) sets the game pak's waitstates: the N (first) access of each waitstate region and its S
  (sequential) access, and SRAM's. A 32-bit ROM access costs an N and an S halfword, and a sequential access at a
  128 KB boundary costs an N access again.
- **Prefetch buffer** (WAITCNT bit 14, GBATEK "GBA GamePak Prefetch"): up to eight halfwords the game pak fetches
  ahead of the CPU's ROM code, one per S access of the region, while the CPU isn't using the game pak bus (internal
  cycles, RAM and IO accesses, halts). A code fetch at the buffer's head takes 1 cycle when the buffer holds it (two
  halfwords for an ARM opcode), or waits only the rest of the halfword being fetched; the fetch after a load or
  internal cycles is served too. A branch or a 128 KB boundary misses: the fetch costs its N or S access and the
  buffer starts again behind it. A data access to the game pak (ROM, EEPROM, SRAM; CPU or DMA), a code fetch outside
  the ROM and a WAITCNT write empty it. The fill is computed from the clock, with no work per cycle. With bit 14
  clear, costs are the plain waitstates. Not modelled: a data access interrupting a halfword fetch halfway (no
  penalty here). The idle-loop skip compares the buffer's state too, and save states keep it ("BUS " v2; a v1 state
  loads with the buffer empty).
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
| 0x060-0x080, 0x084 | SOUND1CNT_L-SOUND4CNT_H, SOUNDCNT_L, SOUNDCNT_X (the PSG channels, their mix and power) | `Psg` |
| 0x082 | SOUNDCNT_H (PSG volume, Direct Sound A and B volumes, sides, timers and FIFO resets) | `DirectSound` |
| 0x088 | SOUNDBIAS | `GbaAudio` |
| 0x090-0x09E | Wave RAM (the bank not playing) | `Psg` |
| 0x0A0-0x0A6 | FIFO_A, FIFO_B (write-only) | `DirectSound` |
| 0x0B0-0x0DE | DMA0-3 SAD, DAD (write-only), CNT_L (write-only), CNT_H | `Dma` |
| 0x100-0x10E | TM0-3 CNT_L (counter / reload) and CNT_H | `Timers` |
| 0x120-0x12A | SIODATA32 / SIOMULTI0-3, SIOCNT, SIODATA8 / SIOMLT_SEND | `Sio` |
| 0x130, 0x132 | KEYINPUT (read-only), KEYCNT | `Keypad` |
| 0x134 | RCNT | `Sio` |
| 0x200, 0x202, 0x208 | IE, IF (write 1 to clear), IME | `InterruptController` |
| 0x204 | WAITCNT | `GbaBus` |
| 0x300 | POSTFLG (low byte), HALTCNT (high byte) | `InterruptController` |

Everything else, such as the JOY Bus registers (0x140-0x15A), is plain storage until the components that use it arrive.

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
| 0x19 | SoundBias | Ramps SOUNDBIAS's level to 0x000 or 0x200 in steps of 2, writing the register and spending 32 cycles per step (the BIOS's delay count of 8, at 4 cycles a loop), so the mixer hears each level. The step and the cycles are assumptions: GBATEK gives only the delay count |
| 0x1A-0x1E, 0x28, 0x29 | The BIOS sound driver | No-ops that log once: games bring their own driver |
| 0x1F | MidiKey2Freq | rate / 2^((180 - key - fine / 256) / 12), reading the rate without BIOS protection as the real one does |
| 0x25 | MultiBoot | Returns 1 (failed): booting a slave over the cable isn't emulated |

The decompression functions take the source and destination in r0 and r1 (BitUnPack its info in r2) and, like
CpuSet, do nothing when the source is in the BIOS. The "WRAM" variants write bytes; the "VRAM" ones write halfwords,
since byte writes to VRAM are doubled or dropped (an LZ77 copy from one byte back reads VRAM before the halfword is
written, as on hardware). Every other SWI prints a line to the error output the first time and does nothing.

**IRQs during a SWI.** The real BIOS runs a SWI in System mode (GBATEK "How BIOS Processes SWIs") with the caller's
CPSR I bit (as mGBA's BIOS replacement does too), so an IRQ is taken in the middle of a long copy. CpuSet (after any
unit), CpuFastSet (after a block of 8 words) and LZ77UnComp (after a flag byte's group) do the same: when the CPU
would take an IRQ (IME, IE and IF, and the caller's CPSR I clear), they keep their progress, move PC back onto the SWI
and return; the IRQ returns to the SWI, which goes on from there, and the caller's registers are as without the IRQ. A
link cable needs it: Emerald's child clears 20 KB with a 30,000-cycle CpuFastSet while the parent sends a word every
~18,700 cycles, and a serial IRQ held until the end of the copy reads the next word's 0xFFFF and ends in
"Communication error". The other decompression functions still run in one go, holding IRQs until they end.

**With a file (a real BIOS).** The file must be exactly 16 KB, or `GameBoyAdvance` throws `InvalidDataException`.
The image is mapped at 0, the CPU starts at 0 in Supervisor mode with IRQs and FIQs disabled, no SWI handler is
installed, and the BIOS boots the game itself, showing its intro. jsmolka's `bios.gba` has been run only with the HLE BIOS.

**In the apps.** Both apps have an optional BIOS setting; AcidBoy ships no BIOS. The desktop has **Settings > GBA
BIOS** (choose a file, any name, or go back to the built-in BIOS) and `--gba-bios <file>` for one run; the mobile app
has **Settings > Emulation > GBA BIOS (optional)**, which copies the chosen file into the app's storage
(`bios/gba_bios.bin`). `AcidBoy.Client.GbaBiosFile` checks only the size (exactly 16 KB; no hash of Nintendo's data is
in the repository). A file that is the wrong size is refused when chosen and the old setting stays. When a GBA game
loads and the configured file is gone or the wrong size, the game runs with the HLE BIOS and the app says so once.
Headless runs refuse a `--gba-bios` file that isn't 16 KB.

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
  DMA2 ([Direct Sound](#direct-sound-a-and-b)) and does video capture on DMA3: it starts at the start of each of lines
  2-161 (VCOUNT 2-161), moving the count latched at enable or at the last repeat, and line 162 clears DMA3's enable bit
  (GBATEK "GBA DMA Transfers"). DMA0 has none. `LatchedCount`
  gives the unit count a channel latched when it was enabled, which the EEPROM uses.
- **Keypad (`Keypad`):** KEYINPUT is active low; `SetButton` maps the facade's buttons (Right, Left, Up, Down, A, B,
  Select, Start, L, R) to its bits. KEYCNT requests the keypad IRQ when any of (OR) or all of (AND) the selected keys
  are held.
- **LCD timing (`Lcd`):** 228 lines of 1232 cycles. The HBlank flag sets at cycle 1006 of each line (960 drawing
  cycles plus a delay) and clears at the line's end. VBlank is lines 160-226 (the flag is clear on line 227). DISPSTAT
  has the VBlank, HBlank and VCount flags and IRQ enables, and VCOUNT the current line. The HBlank DMA runs on
  visible lines only, the VBlank DMA on line 160, where the frame also ends (`FrameCompleted`).

## Serial port: `Sio`

`Sio` follows GBATEK "GBA Communication Ports". The mode comes from RCNT bits 14-15 and SIOCNT bits 12-13. It is the
console's end of the link cable: `GameBoyAdvance` implements the facade's `ILinkPort`, and the link code in
`AcidBoy.Client` moves `LinkWord`s between two consoles through it.

| Mode | What happens |
|---|---|
| Normal, internal clock | Setting the start bit sends SIODATA8 or SIODATA32 to the cable (`ILinkCable.TransferStarted`). The transfer ends after 8 or 32 bits at 256 KHz (64 cycles a bit) or 2 MHz (8 cycles), with the partner's word in the data register. |
| Normal, external clock | The start bit arms the port (`Listening`). When the partner clocks a word in (`Receive`), the port answers its own word and ends 8 or 32 bits at 256 KHz later. |
| Multiplayer | Only the parent (`PlayerId` 0, SI low) can start. Every unit gets busy and SIOMULTI0-3 reset to 0xFFFF; at the end each holds the parent's word, the child's and 0xFFFF for the absent units 2 and 3, with its ID in bits 4-5. The time is 36 bits (18 per unit, GBATEK "Transmission Time") at the baud rate: 5242 cycles at 115200 bps. GBATEK calls the delay between units and the final timeout unknown, so they aren't counted. |
| UART, General Purpose, JOY Bus | The registers keep their values; no data moves. Choosing UART or JOY Bus logs once. |

- **Completion** (the data registers, the start or busy bit clearing and the serial IRQ when SIOCNT bit 14 is set)
  happens in the `Serial` event, so the idle-loop skip sees it as an event.
- **Waiting for the partner:** a master whose bits run out before the reply (`SetReply`) sets `WaitingForLink`;
  `RunFrame` and `RunCycles` stop until the reply or `Disconnect`, and the transfer ends at the next event check. A
  reply that comes first (a local cable answers inside `TransferStarted`) is kept for the end.
- **No cable** is a console with nothing plugged in: SI reads high, so a Multiplayer console is a child whose start
  bit does nothing, SD reads low, an internal-clock Normal transfer shifts in ones, and an external-clock one never
  ends.
- **What the cable can't tell:** a port can't see the partner's mode, so SD ("all ready") reads high whenever a cable
  is plugged, and Normal mode's SI (the partner's SO) reads low. A partner not in a matching mode answers all ones,
  as a missing unit would.
- **`RunCycles`** schedules the `RunLimit` event and steps until it runs, so neither a halt nor a skipped idle loop
  runs past it; the instruction under way finishes, so a slice can end a few cycles late, and the cycles returned say
  how many ran. Frames still end at VBlank: while the console runs in slices, `FrameBuffer` is a copy of the last
  completed frame, so a frame built from slices shows what `RunFrame` would.
- **`TransferRequests`** counts start bits set from 0 and entries into Multiplayer mode (the network link's "in use").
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
- **Not emulated:** the green swap register is only stored.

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
- A new console made from the same cartridge keeps the chip's data and drops any half-sent command.

### Save files

`HasBattery` is true whenever the ROM names a chip or the game pak has a clock, so `EmulatorSession` keeps a `.sav` next to the ROM, as for Game
Boy games (the mobile app keeps it in its library, `saves/<sha1>.sav`):

- **Layout:** the raw chip, as mGBA, VBA-M and NanoBoyAdvance write it: 32 KB for SRAM, 64 KB or 128 KB for flash
  (bank 0 first), 512 bytes or 8 KB for EEPROM. A fresh chip exports its full erased size (0xFF). A shorter file
  fills the start of the chip, a longer one is cut.
- **EEPROM size:** the chip doesn't say its size. An imported file tells it (512 bytes or less make a 512-byte chip,
  more an 8 KB one), and the game's first request (its DMA3 count) overrides that. Until the size is known and
  something is written, the export is empty, so no file is made and a 512-byte save isn't later turned into 8 KB.
- **When:** `SaveDirty` is the chip's `Dirty`, set only by writes that change data (an SRAM or flash byte that gets
  a new value, erasing a sector that wasn't erased, an EEPROM block with new data). The desktop writes a dirty save
  every 120 frames (the mobile app at most every two seconds, as for Game Boy games) and on reset, and writes the save whatever its state when another ROM is opened or the app quits. **Headless runs (`--headless`, `--benchmark`) load the ROM without a session, so they never read or
  write `.sav` files.**
- **Verified:** Pokémon Emerald saved in its truck (START > SAVE), which wrote a 128 KB `.sav` through
  `EmulatorSession`. A new process loading it showed CONTINUE with the saved player, and CONTINUE went back into the
  truck. A run where the game didn't save left `SaveDirty` false and wrote no file.

## Sound

The sound hardware is in `Audio/` (GBATEK "GBA Sound Controller"): the four Game Boy channels (`Psg`), the two Direct
Sound FIFOs (`DirectSound`) and the mixer (`GbaAudio`), the `IAudioSource` the apps read. Nothing allocates per sample.

### PSG: `Psg`

The Game Boy's four channels as the GBA has them (GBATEK "GBA Sound Channel 1-4"): two square waves (channel 1 with
the frequency sweep), the wave channel and noise, with length counters, volume envelopes and the 512 Hz frame
sequencer (`EventId.PsgFrame`). Each register halfword holds the Game Boy's NRxy bytes side by side, so a byte write
behaves as on the Game Boy, trigger and length quirks included. The GBA's changes: the wave channel has two banks of
32 samples (SOUND3CNT_L bit 6 picks the bank played, the CPU reads and writes the other; bit 5 plays all 64) and a
75% volume code. The channels aren't ticked: they catch up to `Scheduler.Now` when sampled or written.
`Psg.Sample` gives each side's sum, -480..480: each channel whose DAC is on adds 2 x its level - 15, over the
channels SOUNDCNT_L enables on that side, times SOUNDCNT_L's volume + 1. SOUNDCNT_X bit 7 powers the PSG; powering
off silences it, clears 0x060-0x081 and ignores writes there (the wave RAM stays writable).

### Direct Sound A and B

`DirectSound` owns FIFO_A (0x0A0), FIFO_B (0x0A4) and SOUNDCNT_H (0x082); GBATEK "GBA Sound Channel A and B - DMA
Sound". Each FIFO queues up to 32 signed 8-bit samples, low byte first. On each overflow of the timer SOUNDCNT_H
selects for it (timer 0 or 1), a FIFO plays its oldest sample, and when 16 bytes or fewer are left it calls
`Dma.RequestFifo`: DMA1 or DMA2, enabled with special timing and aimed at that FIFO, moves four words to it, whatever
its count and word bit say, with the destination fixed. SOUNDCNT_H also sets each channel's volume (50% or 100%),
its sides, and the PSG's volume (25%, 50% or 100%).

### Mixer: `GbaAudio`

GBATEK "GBA Sound Control Registers" and "Sound PWM Control (SOUNDBIAS)":

- **Sampling:** a sample every 512 cycles (`EventId.AudioSample`): 32768 Hz, the rate of SOUNDBIAS's default
  resolution. The resolution bits are stored and read back but don't change the rate.
- **Per side:** the PSG's sum shifted right by 3, 2 or 1 for 25%, 50% and 100% (mGBA's balance, so a full PSG swing at
  100% is about a Direct Sound channel's), plus each Direct Sound channel on that side, its current sample x 2 at 100%
  or x 1 at 50%.
- **Bias and clamp:** the sum plus SOUNDBIAS's level, clamped to 0..0x3FF as the 10-bit DAC does, minus the level
  again. SOUNDCNT_X bit 7 off silences everything.
- **Scale:** x 1/512, so the 10-bit swing around the usual bias of 0x200 is [-1, 1) and a full-scale Direct Sound
  channel is ±0.5.
- **Resampling:** linear interpolation from 32768 Hz to the host rate (`EmulatorOptions.AudioSampleRate`, 48 kHz in
  the apps).
- **High-pass:** the Game Boy core's DC-blocking filter, with the same time constant, removes the bias steps; its
  output is clamped to -1..1 too.
- **Buffer:** one second of stereo floats. When it is full the newest samples are dropped, as in the Game Boy core.

### Recording: `--wav`

`--wav out.wav` (with `--headless` or `--benchmark`) writes the run's sound as a 16-bit stereo WAV at 48 kHz and
prints its frames, peak, RMS and clipped samples. It works for Game Boy games too.

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- emerald.gba --headless --seconds 60 --wav emerald.wav
# [headless] wav: 2879237 frames at 48000 Hz, peak 0.361, RMS 0.0525, 0 clipped samples, saved to emerald.wav
```

That is Pokémon Emerald's intro and title theme: no clipping and no DC offset. Direct Sound starts at 4 s and the PSG at
6 s; the title theme from about 39 s is the loudest part (RMS 0.08). The PSG's notes, measured in quarter-second
windows, sit on the A440 semitone grid (182 of 213 windows within 25 cents), so the PSG's pitch is right, and the
file's length matches the emulated time, so the tempo is right. Left and right are identical because Emerald's
SOUND option defaults to MONO; with STEREO, the two sides differ (Birch's intro). Two Pokémon ROM hacks peaked at
0.52 and 0.36, also with no clipping.

## GPIO and the real-time clock

Some game paks have a 4-bit GPIO port in the ROM chip (GBATEK "GBA Cart I/O Port (GPIO)"). Pokémon Ruby, Sapphire and
Emerald put a Seiko S-3511 real-time clock on it.

- **Port (`Gpio`, `Cartridge/Gpio.cs`):** an `IGpioDevice` on `GbaBus.Gpio`: data at 0x080000C4 (4 bits), direction
  at 0xC6 (1 = the GBA drives the pin) and control at 0xC8 (bit 0: readable). Stores of any width reach it (a byte
  store goes to both halves of its halfword: the ROM bus has no byte selects); reads of 0xC4-0xC9 give the port only
  while control bit 0 is set, and the ROM otherwise, so a game that never enables the port reads its ROM unchanged.
  A pin reads the data latch while the GBA drives it and the chip's level otherwise. Only the 0x08 window decodes the
  port (GBATEK names no mirrors). Reads have no side effects, so `Peek` can go through them.
- **Clock (`Rtc`, `Cartridge/Rtc.cs`):** SCK, SIO and CS on pins 0-2 (GBATEK "GBA Cart Real-Time Clock (RTC)" and,
  for the protocol, "DS Real-Time Clock (RTC)"). A transfer runs while CS is high; the chip samples SIO on SCK's
  rising edges and presents its bits on the falling ones. Every byte travels LSB first; a command is `0110` in bits
  0-3, the register in bits 4-6 and the direction in bit 7, so games that shift Seiko's MSB-first 0x60-0x67 out from
  bit 7 send the same thing. Registers: 0 reset (any access), 2 date and time (7 bytes: year, month, day, weekday,
  hour, minute, second, in BCD), 4 control (1 byte), 6 time (3 bytes); 3 (force IRQ) and the alarm registers are
  accepted and ignored, and 1, 5 and 7 read 0xFF. The hour's bit 7 is the PM flag (read-only in 24-hour mode).
- **Control:** starts at 0x40, a healthy chip in 24-hour mode, as mGBA starts it. The power-off flag (bit 7) would
  clear when read; reset clears the register.
- **Time:** the host's local time from `GbaCartridge.Time.GetLocalNow()`. A date or time the game writes is kept as an
  offset from it, and the chip's reset command clears the offset (the real chip goes back to 2000-01-01 instead).
- **Session clock:** `GameBoyAdvance` is an `ISessionClock`. `UseSessionClock(clock)` makes the clock follow a
  `SessionClock` (a start time plus the console's emulated cycles, in a fixed time zone) instead of the host, so a
  mirrored link's two copies of a console read the same time on two devices; `UseSessionClock(null)` goes back to the
  host. `RtcClock.Follow` rebases the offset onto the session clock, so the time the game reads doesn't jump, and goes
  back to the offset from the host afterwards, so the clock catches up on the time a slow session lost. Neither marks
  the save dirty. The `.sav` footer holds the host's time (`RtcClock.HostTime`) and what the clock would show on it, so
  a file written during a session goes on from real time.
- **Battery (`RtcClock`, `Cartridge/RtcClock.cs`):** the offset and the control register belong to the cartridge
  (`GbaCartridge.Clock`), not the console, so they survive Reset; `Rtc` keeps only the serial transfer. A change marks
  the save dirty, and a game pak with a clock `HasBattery` even without a save chip.
- **In the `.sav`:** mGBA's 16-byte RTC footer after the chip's data (`struct GBASavedataRTCBuffer` in mGBA's
  `include/mgba/internal/gba/savedata.h`, written and read by `GBASavedataRTCWrite`/`GBASavedataRTCRead` in
  `src/gba/savedata.c`): the date and time registers in BCD (year, month, day, weekday, hour, minute, second; the hour
  0-23 without the PM flag, as mGBA reads it), the control register, then the host's time they were taken at as Unix
  seconds (64-bit, little-endian). Loading a file exactly one of the chip's sizes plus 16 bytes (16 alone without a
  chip or for an EEPROM of unknown size) sets the clock to the saved time plus the time that passed since, as mGBA
  does, and gives the chip only its own bytes; a control byte of 1 (older FlashGBX dumps) is ignored, as in mGBA. A
  `.sav` without the footer leaves the clock at the host's time. A footer mGBA wrote in 12-hour mode has no PM
  flag, so its afternoon hours come back as morning ones; AcidBoy's own footers always hold 0-23.
- **Detection (`GbaCartridge.HasRtc`):** Seiko's library ID `SIIRTC_V` at a word-aligned offset, or the game codes of
  Ruby (AXV), Sapphire (AXP), Emerald (BPE), FireRed (BPR) and LeafGreen (BPG). FireRed and LeafGreen have no clock,
  but ROM hacks built on them often add one and keep the game code (mGBA gives Pokémon ROM hacks a clock too); the
  original games never enable the port, so they are unaffected. When `HasRtc` is set, `GameBoyAdvance` puts a `Gpio`
  with an `Rtc` (on the cartridge's `Clock`) on the bus.

## Performance

The core is written for Mono's ahead-of-time code on phones as much as for CoreCLR on the desktop: interface and
delegate calls, bounds checks and span creation cost much more there, and CoreCLR's tiered PGO hides them on a PC.

- **CPU:** decoding through function-pointer tables (above), direct calls to the sealed `GbaBus`, and the IRQ line
  kept up to date in `InterruptController` instead of computed per instruction.
- **Bus:** memory reads and writes go through `Unsafe` on masked offsets, with fast paths for the BIOS, EWRAM, IWRAM
  and the ROM. `Scheduler.Advance` is inlined and rescans its slots only when the next event moves.
- **Idle-loop skip** (`Cpu/Arm7Tdmi.IdleLoop.cs`): games often wait for VBlank by polling a flag in a tight loop
  rather than halting. After a branch, when an iteration came back to the same target with the same registers and
  CPSR, with no write, no read other than RAM or ROM (IO, save chip, GPIO, BIOS, palette, VRAM and OAM reads count as
  side effects), no event, exception, SWI or mode change, every further iteration would repeat it exactly. The CPU
  then lets whole iterations pass at once (`Scheduler.SkipIdle`), as many as end before the next event, so every
  event still runs at its own cycle with the CPU at the same point of the loop. `IdleLoopTests` run programs with
  skipping on and off and compare.
- **Video:** colors go through a 32768-entry BGR555-to-RGBA table (`Lcd.ColorTable`). Lines whose effect changes no
  pixel (with or without windows) are painted back to front, four pixels per 64-bit word, and only semi-transparent
  sprite pixels are redone one by one; full-effect lines keep the per-pixel search. Text backgrounds decode whole
  tiles into the line and skip empty tile rows; bitmap rows copy a word at a time; sprites reject those off the line
  first and draw without a call per pixel.
- **Sound:** the mixer reads its state from fields and calls the PSG channels directly, and the noise channel steps
  its LFSR up to 14 steps at once.

**Exact output.** None of this may change what the console does. Each change was checked against recorded output:
the Game Boy acid tests, jsmolka's ROMs, Emerald screenshots and a 25-second Emerald WAV, all bit-identical, plus the
2,187,395 SingleStepTests vectors. Video changes were also checked against per-frame hashes of 6000 Emerald frames and
a random PPU fuzz over modes 0-5, windows, effects, mosaic, affine and every sprite type.

**Speed** (x real time, unthrottled). Desktop, one development PC, `--benchmark --seconds 30`:

| ROM | Before phase 6 | Now |
|---|---|---|
| Pokémon Emerald (intro) | 4.37x | 19.9x |
| `ppu/stripes` | 20.1x | 38.7x |
| `ppu/hello` | 29.4x | 95.6x |

Phone, Samsung Galaxy A17 (mid-range arm64), Release build, the automation port's `bench 20`
([Development](../development.md)):

| Build | `ppu/hello` | `ppu/stripes` | Emerald intro | Emerald title |
|---|---|---|---|---|
| Before phase 6 (profiled AOT) | 4.62 | 3.75 | 1.03 | 1.02 |
| Full AOT | 4.45 | 3.64 | 1.07 | 0.97 |
| Full AOT, first CPU and video changes | 5.43 | 4.86 | 1.15 | 1.09 |
| Full AOT through LLVM, the same changes | 12.31 | 8.68 | 2.46 | 2.34 |
| Full AOT through LLVM, every phase 6 change | 38.22 | 9.86 | 4.53 | 4.19 |

Full AOT alone is no faster than profiled AOT (Mono's AOT code is about as fast as its JIT); LLVM is what doubles the
speed. Played at its normal pace with sound, Emerald holds 59.7 frames per second (the GBA's rate) on that phone with
no audio underruns.

## Save states

`GameBoyAdvance` implements `ISaveStates` ([Save states](save-states.md)). The state includes the save chip's data
and refuses a state made with another game or another BIOS.

- A component's state lives in its own save and load code. Adding a field means adding it there and bumping that
  chunk's version.
- States are restored in place, into a console built from the same game and options. They never replay IO writes,
  which could start DMA or timers. Scheduled events are saved with their due cycles ("SCHD" v2; a v1 state, from
  before the serial events, loads with them unscheduled).
- The serial port's "SIO " chunk holds its registers and the transfer under way and, from version 2, the partner's
  reply to a master's word under way (a local cable answers as the word starts), so a copy of a parent saved
  mid-word ends it with the child's word, as the original does. A master still waiting for a reply ends its word as
  with nothing plugged in, and a v1 chunk loads without a reply. A state without the chunk (phases 7 and 8) takes the
  registers from the plain IO values the game wrote there.
- The keypad's "KEYS" chunk holds KEYCNT and, from version 2, the buttons held: a press raises the keypad IRQ only
  when it changes what is held, so a loaded console must start from the same buttons. The apps set every button
  before each frame anyway. A v1 chunk keeps the host's buttons.

### Restoring a state exactly

A mirrored link builds each partner's console from its state on the other device, so a console loaded from a state
(the same ROM, BIOS and options) must run exactly as the original: given the same buttons, the same pictures, sound
and state after every frame, whether it runs by frames or in a link's slices, and whether the state was taken at a
frame's end or between slices.

- **The clock's offset is from the clock it followed when saved.** The owner switches its console to the session
  clock, then saves; the device building the copy switches the new console to the same session clock (the same start
  and start cycles, its own `Cycles`), then loads. Loading first and switching afterwards would bring that device's
  host time into the offset.
- **`StateHash`** (`AcidBoy.Core`) is FNV-1a over the state written with `StateWriter.ForHash`, which leaves out the
  host's sound output: the mixer's resampling phase and high-pass capacitors, which depend on the host's sample rate
  (the Game Boy APU's mixer likewise). The same game hashes the same on a desktop at 44100 Hz and a phone at 48000 Hz.
  A real state keeps them, so sound resumes without a click.
- **What a state doesn't hold:** the samples the host hasn't read (a load drops them), the link cable and its
  `LocalLink` offset (a mirrored link plugs the two copies into a new cable), and, while running in slices, the copy
  of the last frame `FrameBuffer` shows: right after a load between slices it shows the frame being drawn until the
  next VBlank. None of these is game state.
- `RestoreEquivalenceTests` compare an original and a copy frame by frame (pictures, sound and `StateHash`), halted,
  in a skipped idle loop, with the prefetch buffer, mid-transfer, with timers, DMA and sound, and with the clock on a
  session clock, by frames and in slices. `MirroredPairTests` (in `Client/`) check that two linked pairs built from
  the same states stay identical, also from states taken while a Multiplayer word is under way. Pokémon Emerald was checked locally the same way: after 3000 frames, the copy and
  the original matched for 10,000 frames, by frames and in slices, restored once and every 500 frames.

## What is missing

- **Sound:** SOUNDBIAS's resolution bits don't change the sampling rate; the HLE SoundBias ramp's step and delay are
  estimates.
- **Clock:** the chip's alarm and interrupt aren't emulated, and its reset keeps the host's time; other GPIO devices
  (solar sensor, rumble, gyro) aren't emulated.
- **Timing:** Stop has no low-power state.
- **Serial port:** UART, General Purpose and JOY Bus modes move no data (so no GameCube link), MultiBoot fails,
  the cable carries two players, not four, and the Wireless Adapter isn't emulated.
- **Apps:** GBA games link everywhere Game Boy games do, but online and over Bluetooth only as fast (mirrored)
  links, so both sides need the same game (see [Link cable](link-cable.md)); of the GBA games, only Pokémon Emerald
  (English) reports results ([Win detection](win-detection.md)).

## Test ROMs

jsmolka's [`gba-tests`](https://github.com/jsmolka/gba-tests) (MIT) are not in the repository. Download the built
ROMs (`arm/arm.gba`, `thumb/thumb.gba`, `memory/memory.gba`, `bios/bios.gba`, `nes/nes.gba`, `ppu/hello.gba`) and run
them headless:

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --headless --seconds 10 --screenshot arm.png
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

Pokémon Emerald (not in the repository) shows the GAME FREAK screen, the intro (the
forest, the mountains, the bike scene, Groudon) and the title screen with their music. After Start it goes straight
to the NEW GAME menu (no "internal battery has run dry" message: the clock answers) and through Birch's introduction,
the name entry and the truck. Its in-game save and CONTINUE work ([Save files](#save-files)), its OPTION menu's
STEREO setting pans the music, and its clock reads the host's time (checked at morning, afternoon and midnight hours).

Two Pokémon ROM hacks run too: one on the Emerald engine (with `SIIRTC_V`, so it gets the clock) reaches its own
new-game option pages, and one on the FireRed engine, which reads the clock with its own code, gets past its
"correct system time could not be read" check thanks to the FireRed game-code rule and starts its introduction.

### Benchmark

`--benchmark` runs headless for the whole `--seconds` (it doesn't stop at a test's end) and prints the emulated
frames, the wall time, the speed against real time and the gen-0 garbage collections:

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --benchmark --seconds 10
# [benchmark] 597 frames in 0.283s: 2108.8 fps, 35.31x real time, 0 gen0 GCs
```

A test ROM mostly runs its final loop, so read its speed as an upper bound, not a game's workload. A game is the real
measure: Pokémon Emerald's intro, with tile backgrounds, sprites and blending on every line, the PSG, both FIFOs and
the mixer. Speeds on a PC and on a phone are in [Performance](#performance). The zero collections show the step
loop, the renderer and the sound allocate nothing.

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
  hand. `CartridgeTests` checks the header and the save type, `SaveChipTests` the chips, `SaveBusTests` the bus
  routing and EEPROM over DMA3, and `SaveFileTests` the `.sav` export and import (sizes, the EEPROM size rule, what
  marks a save dirty).
- **Sound tests** (`PsgTests`, `SoundFifoTests`, `GbaAudioTests`) check the channels' frequencies, envelopes, sweep,
  length, noise and wave banks, the FIFOs and their DMAs, and the mixer's volumes, bias, clamp and resampling.
- **GPIO and clock tests** (`GpioTests`, `RtcTests`) drive the port through the bus addresses and the clock the way
  games do (MSB-first commands, LSB-first data) with a fake `TimeProvider`: reset, control, BCD date and time in 12-
  and 24-hour modes, setting the time, invalid dates, detection and `Peek`. `RtcClockTests` and `SessionClockTests`
  switch the clock to a session clock and back, and check a copy on a host in another time zone reads the same time.
- **State tests** (`SaveStateTests`, `RestoreEquivalenceTests`, `StateHashTests`): see
  [Save states](#save-states).
- **Serial tests** (`SioTests`) link two consoles through a small in-test cable that answers like the local link
  (or holds the word, like a slow network): Normal 8/32 with both clocks, Multiplayer words, IDs and time per baud
  rate, IRQs, no cable, `WaitingForLink` with a late reply and unplugging, and `RunCycles` stopping at its limit
  while halted and in a skipped idle loop, with sliced frames matching `RunFrame`'s.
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

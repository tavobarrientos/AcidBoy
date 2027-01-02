# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

User and developer documentation lives in `docs/` (start at `docs/README.md`); keep it in sync with user-visible changes, along with `README.md`.

## Commands

.NET 10 SDK, C# `latest`, nullable and implicit usings on for all projects (`Directory.Build.props`). Solution: `AcidBoy.slnx` (folders `src/infra` for Core (the facade), GB, GBA, Client and Online.Client, `src/ui` for Desktop and Mobile, `src/server`, `tests`).
Building the whole solution needs the `maui-android` workload, because it includes the mobile app; CI builds every project by path instead.

```sh
dotnet build AcidBoy.slnx                                                # needs the maui-android workload
dotnet test tests/AcidBoy.Tests                                          # all xUnit tests
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~AcidBoy.Tests.GB."       # Game Boy core tests only (or .GBA. or .Client. or .Desktop.)
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~AcidBoy.Tests.GBA."      # Game Boy Advance core tests only
dotnet test tests/AcidBoy.Server.Tests                                   # server integration tests (need Docker; skipped otherwise)
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~LinkTests"  # one class
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~Mbc5Tests.SomeTestName"
dotnet run --project src/AcidBoy.Desktop -c Release -- path/to/game.gb   # windowed (no ROM: opens the menu)
dotnet run --project src/AcidBoy.Desktop -c Release -- rom.gb --headless --seconds 30 --screenshot out.png
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --headless --seconds 10   # GBA test ROMs (jsmolka)
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --benchmark --seconds 10  # emulation speed, runs the full time
dotnet build src/AcidBoy.Mobile -f net10.0-android            # mobile app alone; -c Release -t:Run to deploy (Debug runs too slowly on a phone; Release is full AOT + LLVM, about 6-7 min clean), net10.0-ios on macOS
dotnet run --project src/server/AcidBoy.AppHost                          # Aspire: PostgreSQL + server on :5280 + dashboard on :15280 (needs Docker)
docker compose -f src/server/docker-compose.yml up -d && dotnet run --project src/server/AcidBoy.Server   # same, without Aspire
cd site && npm install && npm run dev                                     # website (landing + docs) on :4321
dotnet ef migrations add <Name> --project src/server/AcidBoy.Server --output-dir Data/Migrations          # local tool (dotnet tool restore)
```

Packages must stay on 10.x versions (the repo targets `net10.0`; the newest releases target net11).

There is no linter config. Test ROMs (Blargg, Mooneye, dmg-acid2/cgb-acid2) are not in the repo. Run them by hand in headless mode, which prints serial output and stops early on Blargg `Passed`/`Failed` or the Mooneye success signature. Note that `dmg-acid2` reference images match only with `--gray` (the default palette is green). jsmolka's `gba-tests` (`arm`, `thumb`, `memory`, `bios`, `nes`) run headless; the runner prints `jsmolka: passed` or `jsmolka: failed test N` at the ROM's final branch to self (`JsmolkaCheck`). All five pass with the HLE BIOS.

Running the desktop app or `SettingsTests`-style code writes to the real settings directory: `%APPDATA%\AcidBoy`, `~/Library/Application Support/AcidBoy` or `~/.config/AcidBoy`.

## Architecture

### Facade (`src/AcidBoy.Core`)

The facade has no dependencies (namespace `AcidBoy.Core`). Apps talk to an emulator only through it, so a second console
can be added as another core. `Emulators.Default` has the Game Boy core and the Game Boy Advance core (`src/AcidBoy.GBA`),
tried in that order; both apps load ROMs through it.

- **`IEmulatorCore`** is a provider per console family: `Recognizes(rom)`, `Load(rom, time)` gives an `IGameMedia`,
  `Create(media, EmulatorOptions)` gives an `IEmulator`.
- **`EmulatorFactory(params IEmulatorCore[])`** picks the core that recognizes a ROM and throws `NotSupportedException`
  otherwise. The factory can't reference the cores (they reference Core), so `AcidBoy.Client` composes the default one:
  `Emulators.Default`. Tests can build a factory with only the cores they need.
- **`IGameMedia`** is the cartridge (title, `GamePlatform`, battery saves, rumble, ROM extension); it outlives resets.
- **`IEmulator`**: frame buffer and size, `ScreenArea`, `FramesPerSecond`, `RunFrame()`, `SetButton(player, Button, down)`,
  `IAudioSource Audio`, `ColorCorrection`. `Button` lives here (ordinals 0-7 as on the Game Boy, plus `L` and `R`).
- **Buttons per console:** `Buttons.For(family)` is 8 for the Game Boy and 10 for the GBA; `Buttons.HasShoulders(family)`
  is true when it is more than `GameBoyCount`. Loops over buttons use `Buttons.Count` (cores ignore buttons they lack);
  keep `GameBoyCount` for Game Boy-specific meanings.
- **The shoulder rule (both apps):** a game button beats a hotkey while the game has it. On a game with L/R
  (`HasShoulders(emulator.Family)`), inputs bound to L or R trigger no hotkey, so the shoulders are L/R and only the
  right trigger (and Tab on the desktop) fast-forwards. On Game Boy games the shoulders work as before (right shoulder
  fast-forwards). Desktop: `InputManager.ShouldersAreButtons`, set by `DesktopApp` each frame. Mobile:
  `GamepadMapper.ShouldersAreButtons` through `Gamepads`, set by `PlayPage`. Touch L/R appear only
  on games with L/R (generated layout, or a skin's `l`/`r` elements).
- **Optional capabilities** are small interfaces a core implements or not, tested with `is`:
  `IHasMonochromePalette`, `IHasBorder` (SGB border), `IMemoryInspector` (`Peek`, for automation), `ISaveStates`,
  `ISessionClock` (`UseSessionClock(SessionClock?)`: the cartridge clock follows a `SessionClock`, a `TimeProvider`
  from a start time plus the console's emulated cycles, or the host again with null; switching to it never jumps),
  `ICatchUpClock` (`CatchUpClock(elapsed)`, Game Boy only: the MBC3 clock runs on emulated time, so the apps move it
  forward after a state load (`DesktopStates`, `EmulatorHost`), after sleep (`SleepWatch` in the desktop's loop) and
  after the phone app's background (`EmulatorHost.Leave`/`Return`); never while linked, and never in `LoadState`).
- **`StateHash.Of(ISaveStates)`:** FNV-1a over the state with `StateWriter.ForHash` set, which leaves out the host's
  sound output (resampler phase, high-pass filter), so a mirrored link's two devices hash the same at any sample rate.
- **Save states (`ISaveStates`):** `SaveState(StateWriter)` / `LoadState(StateReader)`, between frames. The state is
  a tree of chunks (4-character tag, `uint16` version, `uint32` length, then fields and child chunks), little-endian,
  no reflection. `StateReader.OpenChunk(tag, maxVersion)` finds a chunk among its siblings, refuses a newer version,
  and `EndChunk` skips unread bytes, so appended fields don't break older readers. Every problem is a `StateException`
  with a message for the player. A state includes the battery save and is loaded in place, never by replaying IO
  writes. The file around it (`ACBS` header, PNG thumbnail, Brotli) is in `AcidBoy.Client.SaveStates`; page:
  `docs/emulator/save-states.md`.
- **Link cable (`Link.cs`, `ILinkPort`):** an optional capability for any console. A port runs in slices of its own
  cycles (`RunCycles`, `Cycles`, `CyclesPerFrame`, `CyclesPerSecond`) and moves `LinkWord`s (data plus 8, 16 or 32
  bits): the clocking side calls its `ILinkCable.TransferStarted`, the partner's `Receive` answers and the answer comes
  back through `SetReply` (`WaitingForLink` until then). The cable sets `PlayerId` (0 parent, 1 child). `LocalLink`,
  `NetworkLink` and `LinkStepping` work on it, so both ends must be the same family. The online result trackers
  read any console through `IMemoryInspector` (the frame hook passes an `IEmulator`).

### Game Boy core (`src/AcidBoy.GB`)

The Game Boy core (namespace `AcidBoy.GB`) depends only on the facade and is platform independent: `GameBoyCore`
implements `IEmulatorCore`, `GameBoy` implements `IEmulator` and the capabilities, `Cartridge` implements `IGameMedia`.
`InternalsVisibleTo` exposes its internals to the tests.

- **Timing is driven by the CPU's memory accesses.**
  - `Cpu.Step()` runs one instruction. Every memory access or internal delay calls `Bus.Tick()`.
  - `Bus.Tick()` advances the timer, serial port, PPU, APU and (if `Cartridge.RequiresTick`) the cartridge by one M-cycle.
  - Time is counted in 4 MHz "dots" (`Bus.ElapsedDots`). The PPU and APU get 2 dots per M-cycle in CGB double speed, while the timer and serial port follow the CPU clock.
  - `GameBoy.RunFrame()` and `RunDots(n)` are the only entry points that run the emulator. Both return early while `Serial.WaitingForLink` is set.
- **No `IsCgb` checks.** Every difference between consoles goes through `Hardware.HardwareModel`:
  - `Features` flags, RAM bank counts, post-boot registers, clock rate and `CanRun(header)`.
  - Built-in singletons: `Dmg`, `Mgb`, `Cgb`, `Agb`, `Sgb`, `Sgb2`.
  - Components query capabilities (`Model.Supports(HardwareFeatures.X)`).
  - There is no boot ROM. The model supplies the state the boot ROM would have left.
- **SGB** (`Sgb/`):
  - Hooks the joypad register: `SgbPacketReceiver` decodes P1 writes into packets.
  - Hooks the PPU: it reads `Ppu.ShadeFrame` and colorizes it per 8x8 cell, adding an optional 256x224 border.
  - The output size is variable, so use `GameBoy.FrameWidth`/`FrameHeight` rather than the screen constants.
- **Cartridges** (`Cartridges/`):
  - To add a mapper, subclass `Cartridge` and register its type codes in `Cartridge.Load`.
  - Battery state beyond plain RAM goes through `ExportSaveData`/`ImportSaveData`. MBC3's RTC appends the 48-byte VBA-M/BGB footer.
- **Link cable** (`Link/`, `Serial.cs`): `GameBoy` is an `ILinkPort` through `Serial` (explicit members; `RunCycles` is
  `RunDots`, which may overshoot to the instruction boundary, and returns the dots run).
  - `Serial.Link` (an `ILinkCable`) gets an 8-bit `LinkWord` when the internally clocked side starts a transfer.
  - The partner answers through `Serial.ReceiveFromMaster(byte)`. That method returns its SB (even when not armed) and completes the transfer only if it is armed with the external clock.
  - The master gets the answer through `SetReply(byte)`. If no reply has arrived by completion, `WaitingForLink` stalls the console.
  - `LocalLink(ILinkPort parent, ILinkPort child)` wires two in-process consoles of any family together. For non-Game Boy ports
    it keeps time (`KeepsTime`): the child follows the parent's clock and gets each word at the cycle it was sent;
    a word that finds the child past that cycle grows the child's offset. `NetworkLink` does the same for a GBA
    `Listening` port, which there runs with no lead while synced (player 1 only, so two listening sides still take
    turns); a word found `LongStep` past its time (an HLE BIOS call) waits `LateGrace` more so the game takes the last
    word's IRQ first; a waiting GBA master takes a word at once (two masters starting together would hang).
  - Transfers move whole bytes; individual bits are not clocked.
- **Save states:** `GameBoy` implements `ISaveStates`. A component's state lives in its Save/Load; adding a field means
  adding it there and bumping that chunk's version. States restore in place, never by replaying IO writes. As for the
  GBA, a console restored from its state must run bit-identically to the original (mirrored links;
  `GB/RestoreEquivalenceTests`, `Client/GbMirroredPairTests`): held buttons are in the state (`JOYP` v2), and so is a
  reply already received mid-transfer (`SER ` v2); a hash leaves out the PPU's RGBA buffers (painted with the host's
  palette). `ISessionClock` is a no-op: the MBC3 clock counts the console's own dots and is whole in the state.

### GBA core (`src/AcidBoy.GBA`)

The Game Boy Advance core (namespace `AcidBoy.GBA`) depends only on the facade and is platform independent: `GbaCore`
implements `IEmulatorCore`, `GameBoyAdvance` implements `IEmulator`, `IMemoryInspector` and `ILinkPort`, `GbaCartridge` implements
`IGameMedia` (`HasBattery` when there is a save chip or a clock, so the apps write `.sav` files). `InternalsVisibleTo` exposes its
internals to the tests. It plays games with sound, saves and the cartridge clock (Emerald runs through a new game to an
in-game save and CONTINUE). Page: `docs/emulator/gba-core.md`.

- **It is in `Emulators.Default`**, after the Game Boy core, so both apps open `.gba` files. The desktop still accepts
  `--experimental-gba` (it only prints a note, `Options.Notes`); `WithExperimental` is gone.
- **Timing is driven by the `Scheduler`, not by ticking.**
  - `Scheduler.Now` counts 16.78 MHz cycles. The bus calls `Advance` (inlined; it rescans the slots only when the
    next event moves) with each access's cost, and the CPU reports internal cycles through `IArmBus.Idle`.
  - Components schedule their next event in one slot per `EventId` (LCD HBlank and line end, timer overflows, DMA
    starts, the mixer's sample, the PSG's frame sequencer, a serial transfer's end, `RunCycles`' limit, last); handlers
    get how late they run and reschedule from the due time. Nothing allocates per event. New events go at the end
    (ties run in `EventId` order); `SCHD` v1 states load into the prefix.
  - Timers are computed lazily from their start cycle; only overflows are events.
  - `GameBoyAdvance.RunFrame()` steps the CPU until the LCD enters VBlank (`Lcd.FrameCompleted`), or 280,896 cycles,
    or `WaitingForLink`. `RunCycles(n)` (the link's slices) stops at the `RunLimit` event, so halts and the idle-loop
    skip stop there too; while sliced, `FrameBuffer` is a copy taken at each VBlank.
- **`IArmBus` is the CPU's only view of the system.** 8/16/32-bit reads and writes take an `Access`
  (`NonSequential`/`Sequential` plus `Code` for fetches) and charge their own waitstates; plus `Idle`, `IrqLine`
  (IME and IE & IF), `WakeLine` (IE & IF, ends a halt) and `IdleUntilNextEvent`. `GbaBus` and the tests' flat
  `TestArmBus` implement it. The CPU rotates misaligned loads itself; the bus reads aligned units. Single STR/STRH
  pass the address unaligned and the bus aligns it, except the 8-bit save region, where it picks the byte stored.
  `GbaBus` reads and writes memory through `Unsafe` on masked offsets, with fast paths for BIOS, EWRAM, IWRAM and ROM.
  The game pak prefetch buffer (WAITCNT bit 14, `GbaBus.RomFetchCost`) is computed from `Scheduler.Now`, with no
  per-cycle work; with bit 14 clear every cost is the plain table lookup.
- **CPU (`Arm7Tdmi`, `Cpu/`):** tables built once of function pointers to static methods (`delegate*`, hence
  `AllowUnsafeBlocks` in `AcidBoy.GBA.csproj`: 4096 ARM entries by bits 27-20 and 7-4, 1024 Thumb entries by bits 15-6),
  so decoding is one lookup and one indirect call, no delegate. The CPU (and DMA) call the sealed `GbaBus` directly
  (`Cpu/Arm7Tdmi.Bus.cs`), falling back to `IArmBus` for test buses; the IRQ line is cached in `InterruptController`.
  `R[15]` reads as + 8 / + 4; write it only through `Branch`. A fetch is sequential except after a data access or
  internal cycles. Keep the step loop free of allocations, LINQ, delegates and interface calls (the phone runs Mono AOT,
  where they cost far more than on CoreCLR).
- **Idle-loop skip (`Cpu/Arm7Tdmi.IdleLoop.cs`):** after a branch, when an iteration came back to the same target with
  the same registers, CPSR and prefetch buffer state (`GbaBus.PrefetchSignature`) and no write, no read other than
  RAM/ROM, no event, exception, SWI or mode change (`GbaBus.SideEffects`, `Scheduler.EventsRun`), whole iterations
  up to the next event are skipped with `Scheduler.SkipIdle` (and `GbaBus.SkipPrefetch`). It must stay exact: every event still runs at its own cycle with the CPU at the same point of
  the loop (`IdleLoopTests` compare skipping on and off). Anything new that can change an iteration's outcome must
  bump the epoch.
- **Exact output:** performance changes to the core must keep its output bit-identical (frames, sound, test ROM
  results, SingleStepTests); check them against recorded output before and after.
- **IO (`IoRegisters`):** 16-bit registers each component registers handlers for (`Register(offset, read, write)`);
  byte writes arrive as masked halfword writes. Unregistered registers act as plain memory. Adding hardware means
  registering its halfwords; a second registration of one throws.
- **BIOS (`Bios/`):** without `EmulatorOptions.GbaBiosPath`, `GbaBios` builds an HLE image (vectors and the IRQ
  handler at 0x128, no Nintendo bytes), sets the post-boot state and starts at 0x08000000; `HleBios` is the CPU's
  `ISwiHandler` (SoftReset, RegisterRamReset, Halt, Stop, IntrWait, VBlankIntrWait, Div, DivArm, Sqrt, ArcTan,
  ArcTan2, CpuSet, CpuFastSet, GetBiosChecksum, BgAffineSet, ObjAffineSet, the decompression SWIs 0x10-0x18 (VRAM
  variants write halfwords), SoundBias, MidiKey2Freq, MultiBoot failing; the sound driver SWIs and others log once). Protected BIOS reads
  give `GbaBus.BiosLatch`. With a path, the 16 KB file boots from 0 with no SWI handler. The apps set it from their optional BIOS setting through
  `AcidBoy.Client.GbaBiosFile`.
- **Video (`Video/`):** `Lcd` keeps the timing and calls `Ppu.RenderLine` at each visible line's HBlank.
  `VideoRegisters` parses 0x008-0x054 (affine reference latches); `BackgroundRenderer` and `SpriteRenderer` fill
  `BgLine`/`ObjLine` (BGR555, bit 15 = transparent; sprites with the OBJ cycle budget); `Compositor` does priority,
  windows and effects, converting colors through the 32768-entry `Lcd.ColorTable`. Fast paths: lines whose effect
  changes no pixel (windows allowed) are painted back to front, four pixels per 64-bit word, with semi-transparent
  sprite pixels redone one by one; full-effect lines keep the per-pixel search. Text backgrounds decode whole tiles
  into the line and skip empty rows; sprites reject off-line ones first. VRAM reads use `Unsafe` with each bound noted
  in a comment. No allocations per line or pixel; decode per tile row, not per pixel.
- **Saves (`Saves/`):** `GbaCartridge.SaveType` from the ROM's ID string; `Sram`, `Flash` (64 KB Panasonic, 128 KB
  Sanyo) and `Eeprom` (width from `Dma.LatchedCount(3)`) behind `ISaveChip`, on `GbaBus.SaveChip` at 0x0D-0x0F.
  `Peek` never moves a chip's state. The `.sav` is the raw chip (mGBA/VBA-M layout); `Dirty` only when data changes;
  an EEPROM of unknown size never written exports nothing. Headless runs don't use `EmulatorSession`, so they never
  read or write `.sav` files.
- **Sound (`Audio/`):** `Psg` (the four Game Boy channels, NRxy bytes side by side in each halfword, catching up to
  `Scheduler.Now` when sampled or written, `EventId.PsgFrame` at 512 Hz); `DirectSound` (FIFO_A/B and SOUNDCNT_H;
  timer overflows play samples and call `Dma.RequestFifo`, DMA1/2 special timing); `GbaAudio` (`IAudioSource`: a
  sample every 512 cycles (`EventId.AudioSample`, 32768 Hz), PSG >> by SOUNDCNT_H's volume plus Direct Sound x 2/x 1,
  plus SOUNDBIAS clamped to 10 bits, x 1/512, linear resampling to the host rate, the GB core's high-pass). The
  desktop's `--wav` records a headless run.
- **GPIO and clock (`Cartridge/`):** `Gpio` (`IGpioDevice` on `GbaBus.Gpio`: 0x080000C4/C6/C8, in the 0x08 window
  only; reads give the port only while control bit 0 is set) and `Rtc` (Seiko S-3511: LSB-first bytes, reset, control,
  date/time, time; control starts 0x40; time is `GbaCartridge.Time.GetLocalNow()` plus an offset the game sets, kept in
  the cartridge's `RtcClock` so it outlives Reset, and saved after the chip in the `.sav` as mGBA's 16-byte RTC footer). `GbaCartridge.HasRtc`: `SIIRTC_V`, or game codes AXV/AXP/BPE and BPR/BPG (for ROM hacks).
- **Save states:** `GameBoyAdvance` implements `ISaveStates`. A component's state lives in its Save/Load; adding a
  field means adding it there and bumping that chunk's version. States restore in place (scheduled events included),
  never by replaying IO writes. A console restored from its state must run bit-identically to the original (mirrored
  links depend on it; `RestoreEquivalenceTests`, `MirroredPairTests`): anything that changes what a game does belongs
  in the state (held buttons are, `KEYS` v2; a reply already received mid-word is, `SIO ` v2). Clock order: switch a
  console to its session clock before saving, and a fresh copy to the same clock before loading.
- **Serial port (`Sio`, GBATEK "GBA Communication Ports"):** SIODATA32/SIOMULTI0-3, SIOCNT, SIOMLT_SEND/SIODATA8 and
  RCNT; Normal 8/32 (internal clock 256 KHz / 2 MHz, external clock armed as `Listening`) and Multiplayer with two
  players (0xFFFF for units 2-3; 36 bits at the baud rate). The master calls `Cable.TransferStarted` last (a local
  cable answers re-entrantly); ends, busy and the IRQ happen in `EventId.Serial`; bits run out with no reply →
  `WaitingForLink`. No cable = nothing plugged in (SI high, SD low, Multiplayer start ignored, internal clock shifts
  in ones). The cable can't see the partner's mode: SD is high whenever one is plugged. UART/JOY Bus keep their
  registers and log once; JOY Bus registers stay plain IO. State chunk `SIO ` (read with `TryOpenChunk`; older
  states take the registers from plain IO). Emerald uses these registers at boot (64 Normal 32-bit transfers, General
  Purpose, JOY Bus and Multiplayer modes), so check the golden output after any change.
- **Not there yet:** UART, JOY Bus, MultiBoot, more than two players.
- **Tests** live in `tests/AcidBoy.Tests/GBA/` (`AcidBoy.Tests.GBA`): CPU tests on `TestArmBus` via `CpuHarness` with
  `ArmAsm` encoding instructions, component tests through the scheduler and IO table, console tests on ROMs from
  `GbaTestRoms.Create` (header without logo bytes, ARM code at 0x080000C0 or Thumb code at 0x080000C8 behind a `bx` stub). `CpuSingleStepTests` runs the
  SingleStepTests/ARM7TDMI vectors only when `ACIDBOY_ARM_TESTS` names their folder. No Nintendo BIOS, logo or games
  in the repo; cite GBATEK sections in comments.

### Shared client code (`src/AcidBoy.Client`)

Platform-free code used by both apps, with no packages: `Emulators.Default` (the `EmulatorFactory` with every core: Game Boy, then Game Boy Advance), `GbaBiosFile` (the optional GBA BIOS:
`Validate` checks only the size, 16 KB, never hashes; `Resolve` gives the path to pass, or null for the built-in HLE BIOS with a message the
app shows once; `InstallAsync` copies a picked stream), `EmulatorSession` (a ROM plus its save, loaded through the factory; a file path puts the
`.sav` next to the ROM, a byte array takes an explicit save path; `CreateCopy()` gives a fresh console of the same
game that never writes a file, for a mirrored link's partner), `GameLibrary` (the mobile app's ROM copies, saves and
`library.json`, keyed by SHA-1, with play time and No-Intro names; a copy is `roms/<sha1><ext>` with the media's
`RomExtension` kept in `GameEntry.RomExtension`, null meaning `.gb` for older libraries; takes an optional
`EmulatorFactory`; `StatesFolder(game)` is `states/<sha1>/`, deleted by `Remove`; `ExportSave`/`CheckSave`/`ImportSave`/
`RestoreReplacedSave` move `.sav` files while the game is closed: `BatterySaveFile` checks the size against the
cartridge, the save replaced is kept as `.sav.replaced`, and `auto.state` is deleted because it holds the old save), `GameDatabase` (looks games up by SHA-1 in libretro's
No-Intro DATs, one per console, downloaded only when that console's games are looked up and cached monthly, and builds libretro-thumbnails box-art URLs), `EmulatorHost` (runs a session on its own thread, paced by audio, with per-source button
masks, fast-forward, a live SGB border switch and a locked copy of the newest frame), `AudioRingBuffer`, `FrameBlender`,
`DmgPalettes`, and the setting definitions both apps share: `VideoFilter` and `HardwareModels`. `SaveStates/` holds
`SaveStateFile` (the `ACBS` container v1: family, ROM SHA-1, date, app version, PNG thumbnail, then the core's state in
Brotli; `Capture`/`Apply`) and `SaveStateStore` (one game's folder: `auto.state` (`AutoSlot` 0) and `1.state` to
`9.state`, atomic writes, headers-only `List`, other ROMs' states refused, `BackupBatterySaveOnce` copies the `.sav` to
`.sav.bak` before the first load; `Apply` puts the console back if the core refuses a state partway; `Export` copies a
slot's file as is, `Import` reads a whole file, checks it (magic, version, Brotli payload, this ROM) and writes it
atomically without loading it, `Check` does the same for a path without writing, and `SuggestedName` gives
`<title> - slot N - yyyy-MM-dd HH.mm.state` safe on every system; both apps move states between devices with them).
`EmulatorHost.CanUseStates` (an `ISaveStates` core, not linked, no benchmark), `SaveStateAsync(store, slot)` and
`LoadStateAsync(store, slot)` work between frames under the emulation lock, also while paused, with the file I/O off
the lock. `Input/` holds the mobile app's controllers: `PadBindings` (`PadControl`s, inputs by position, to `PadAction`s; stored by
name, tolerant `Parse`) and `GamepadMapper` (what each device holds to an `EmulatorHost`'s buttons and fast-forward, players
by first use, `CaptureNext` for the settings). `Skins/` reads the mobile
app's skin packs (`SkinParser` for `skin.json`, `SkinPack` unzipping with limits, `SkinStore` for imported skins,
`SkinPlacement`, and `SkinChoice` for game, then console, then global; format in `docs/emulator/mobile-skins.md`). `SkinDefinition.CurrentFormat`
is 2: format 2 added the `l`/`r` inputs, a pack without `format` is format 1, and `l`/`r` in a format-1 pack is refused. `Automation/` holds `AutomationServer`
(a loopback command port: frame-exact scripted presses through `EmulatorHost.RunScript`, RAM peeks through `Inspect`, PNG
pictures; buttons `l`/`r` included; `savestate`/`loadstate SLOT` in the store the app gives through `States`;
protocol 3), which the mobile app starts only when built with `-p:AcidBoyAutomation=true` (see `docs/development.md`). `Link/` holds the link cable
both apps use, on any `ILinkPort`: `NetworkLink`, `LinkStepping` (the local 8-slice interleave and the network frame, in the
console's `CyclesPerFrame`; `MaxLead(internet, cyclesPerFrame)`), `LinkDiscovery` (UDP 5739 LAN
search) and `PacketStream` (a stream over small packets, for Bluetooth LE). `EmulatorHost` runs a linked second game of the
same family (`AttachPartner`, player 1's buttons) or a `NetworkLink` (`AttachNetwork`), calling the link only on its emulation thread under
its lock, and keeps polling it every 16 ms while paused. A mirrored `NetworkLink` (`Mode`, below) runs through
`RunMirroredFrame` there, showing and playing only its own console. The mobile app offers the
desktop's settings, except window and keyboard ones; a setting added to one app belongs in the other too.
`AttachNetwork(link, frameDone)` takes an optional per-frame hook (`Action<IEmulator>`), run on the emulation thread after each lockstep frame
while that link is plugged in (the mobile app's online result tracking). Its tests live in
`tests/AcidBoy.Tests/Client/`. The desktop project has a global `using AcidBoy.Client`.

### Shared online client (`src/AcidBoy.Online.Client`)

The emulator side of AcidBoy Online for both apps, kept out of `AcidBoy.Client` because it needs the SignalR client
package: `OnlineClient` (namespace `AcidBoy.Online`, like the contracts), `IOAuthBrowser`/`OAuthRequest` (PKCE and the
start URL; the desktop's `OAuthLoopback` and the phone's `WebAuthBrowser` implement it), `OnlineText` (friend, match and record
texts for both apps), `UnreadChat`, `MatchResults` and the result
trackers in `Games/` (`AcidBoy.Online.Games`). Its types are internal, visible to `acidboy` (the desktop assembly),
`AcidBoy.Mobile` and both test projects. Tracker tests live in `tests/AcidBoy.Tests/Client/`.

### Mobile (`src/AcidBoy.Mobile`)

.NET MAUI (Android + iOS) with SkiaSharp; in `AcidBoy.slnx` (`src/ui`); CI builds it by path. It clears `TargetFramework` from
`Directory.Build.props` and adds `net10.0-ios` only on macOS.

- `Pages/`: `LibraryPage` (file picker into `GameLibrary`), `PlayPage` (an `SKGLView` drawing the frame and the
  controls, split in two for a linked second game, a dispatcher timer, the pause menu, lifecycle: pauses and saves when
  the window stops), `LinkPage` (the link cable choices), `SettingsPage` (`MobileSettings` over `Preferences`),
  `StatesPage` (the pause menu's Save state / Load state: Auto (load only) and slots 1-9 with thumbnails; buttons
  hidden for cores without `ISaveStates`, disabled with the reason while linked or in an online match).
- **Auto resume** (`MobileSettings.AutoResume`, on by default): `PlayPage` writes the auto slot after the `.sav` when
  the game is left (awaited on Quit, started at once on going to the background); `LibraryPage` asks "Resume where you
  left off?" when the game's store has an auto state, and `PlayPage` then loads it before the first frame.
  `AutomationHub` gives the automation server the open game's store.
- `Game/Online/`: `OnlineService` (`App.Online`, created on first use: one `OnlineClient` polled on the main thread,
  servers in `MobileSettings.OnlineServers`, refresh tokens in `SecureStorage`, no teardown in the background),
  `WebAuthBrowser` (`WebAuthenticator` back to `OnlineProtocol.AppRedirectUri`, `acidboy://auth/callback`, registered
  by `Platforms/Android/WebAuthCallbackActivity` and the iOS `CFBundleURLTypes`), `OnlineMatch` (tracker on the
  emulation thread, reports from the page). `PlayPage` shows the game to the lobby, asks challenges from any page and
  on `MatchReady` calls `LinkManager.StartOnline` at once (the relay ticket lasts 30 s). Pages: `OnlinePage` (pause
  menu) and `OnlineServersPage` (Settings > Online), built from `ListRows`. The pages under `OnlinePage` (friends, a
  player, match history, a match, leaderboards) derive from `OnlineSubPage`, which rebuilds on `OnlineClient.Version`;
  views typed in go in its `Header`, which isn't rebuilt. `ChatPage` appends lines instead of rebuilding.
  `OnlineService.Unread` counts unseen chat, and `PlayPage` shows it over the game and asks room invites. `-p:AcidBoyCleartext=true` allows plain
  http to a development server; Release keeps .NET's exception messages (`UseSystemResourceKeys=false`).
- `Game/Link/`: `LinkManager` (opens local, Wi-Fi, Bluetooth and online relay links on the page's `EmulatorHost`), `IBleLink`/`BleLinks`
  (GATT host and join behind a `PacketStream`; UUIDs in `BleUuids`), `LinkPlatform` (Android multicast lock).
- **Release on Android** is a single APK for `android-arm64` and `android-x64` only, fully compiled ahead of time
  through LLVM (`RunAOTCompilation`, `EnableLLVM`, `AndroidEnableProfiledAot` off): profiled AOT left the emulator
  cores to Mono's JIT, and LLVM more than doubles their speed over Mono's own code generator (Emerald 1.15x to 2.46x
  real time on a Galaxy A17). A clean Release build takes about 6-7 minutes; the APK is about 60 MB.
- GBA games open from the library like Game Boy games (`Emulators.Default`). The link cable takes GBA games on this phone and over
  Wi-Fi (`PlayPage.CanLink`), and over Bluetooth and Online (`PlayPage.CanPlayOnline`) only as mirrored links:
  `LinkManager` sets `RequireMirroring` for both, and the lobby's same-game rule is `OnlineGames.Problem` (the desktop's
  `LinkRules.OnlineGameProblem`, same text). A second game must be the same console. The optional GBA BIOS (Settings > Emulation) is copied to
  `AppDataDirectory/bios/gba_bios.bin`; `MobileSettings.HasGbaBios` stores only a flag (the app folder can move on iOS),
  and `LibraryPage` shows `TakeGbaBiosMessage()` once when a chosen BIOS can't be used.
- `Game/Skins/`: `SkinManager` (built-in packs `classic`, `berry` and `advance` (format 2, for GBA games, the default of
  `MobileSettings.SkinGameBoyAdvance`) from `Resources/Raw/Skins/<id>/`, made by `tools/make_builtin_skins.py`,
  plus imported ones; resolves a game's skin), `LoadedSkin` (decoded pictures). `TouchControls` lays out, hit-tests and
  draws a list of controls, generated in code for the default look or placed from the skin's layout. `PlayPage` swaps
  skins on its drawing thread's next frame. Settings > Skins is `SkinsPage`.
- `Game/`: `GameInfoUpdater` (background name and box-art lookups for the library, screenshots as a fallback cover), `TouchControls` (layout per orientation, multi-touch hit testing, Skia drawing), `ScreenEffects` (the desktop shader in SkSL), `Gamepads` (static wrapper over
  `GamepadMapper`; the platform code reports inputs by position through `SetKey` and `SetAxes`), `IAudioSink`/`AudioSinks`, `Fullscreen`.
- `Platforms/Android` (namespace `AcidBoy.Mobile.Droid`; `MainActivity` stays in `AcidBoy.Mobile`): key and motion
  events from controllers (by device id, for two players), an `AudioTrack` writer thread, `AndroidBleLink`.
  `Platforms/iOS` (`AcidBoy.Mobile.Apple`): `AVAudioEngine` source node, GameController, `AppleBleLink` (CoreBluetooth;
  only builds on macOS, so check it in CI).
- `.github/workflows/mobile.yml` builds the APK (artifact) on Linux and the iOS simulator app on macOS.
- `.github/workflows/release.yml` (manual, with a version input) builds every app (desktop zips/tar.gz, `AcidBoy.app`
  from `packaging/macos`, the AppImage from `packaging/linux`, the APK signed from the `ANDROID_*` secrets, an unsigned
  IPA), calls `server.yml` (`workflow_call`) for the image and archives, then `gh release create --target` makes the
  tag and the release with notes from `.github/scripts/release-notes.sh` (commits since the last `v*` tag, grouped by
  subject prefix). Guide: `docs/development.md`, "Releasing".

### Desktop (`src/AcidBoy.Desktop`)

Raylib-cs handles the window, graphics, audio and keyboard. SDL3 (`ppy.SDL3-CS`) handles gamepads only.

- **`DesktopApp`** is the hub: main loop, pacing, menus, hotkeys and the link-cable modes.
  - Emulation is paced by audio: `Emulate()` runs frames until `AudioOutput` has enough buffered.
  - `StepFrame` has three paths:
    - Network: `NetworkLink.Run`.
    - Local link: two consoles interleaved in 8 slices per frame.
    - Plain `RunFrame`.
- **`EmulatorSession`** owns one loaded ROM plus its `.sav` file. A local link holds a second session (`_partner`). Linking a ROM with itself uses `.2.sav` for the second save.
- **`NetworkLink`** (in `AcidBoy.Client/Link`, globally imported) is a BGB-style lockstep over TCP (default port 5738):
  - Each side runs slices of 1/8 frame and reports `Time`. It may not run more than `MaxLead` cycles ahead of its peer.
    Slices, leads and the idle second come from the attached port's `CyclesPerFrame`/`CyclesPerSecond`.
  - The message format is versioned by `ProtocolVersion` (8: `Hello` carries the console family, mixing families is
    refused, and a flags byte: bit 0 offers a mirrored link, bit 1 a console is attached; `Transfer`/`Reply` carry a
    `LinkWord`). Bump it when the wire
    format changes. `Host`/`Join`/`Connect` take the game's family; the host is player 0. Each link reads on its own
    thread.
  - **Mirrored links** (`LinkMode.Mirrored`, `NetworkLink.Mirror.cs`): when both sides offer it (`AllowMirroring`,
    the "Network link" setting, plus a `MirrorPartnerFactory`, which `EmulatorSession.CreateCopy` supplies) and run the
    same ROM (GB or GBA), each side sends its console's state (Brotli, `State` chunks of 16 KB at most) and runs both consoles
    on a fresh `LocalLink` (host = parent), exchanging only buttons `InputDelay` frames ahead (the host picks it from
    the slowest of ten probed round trips after a warm-up one, 1-12; the state goes out from its own thread, with
    `MirrorStartProgress`). `StateHash`es every 60 frames; a mismatch closes the link with `OutOfStep`. A partner
    whose `LoadState` fails sends `Decline` and both stay classic. A reset or another game ends a mirrored link.
    Otherwise the link is classic (the per-word lockstep above). `RequireMirroring` (online and Bluetooth links, set
    before `Attach`): a GBA link always offers mirroring, never runs classic (`Run` stalls until the session starts)
    and closes with `NeedsSameGame` or `MirrorDeclined` when it can't mirror. Game Boy links ignore it: they offer mirroring only when allowed and fall back to classic
    (different ROMs, or a state from another forced hardware model that won't load). `LinkModeText`
    gives the status text for both apps.
  - `Poll()` must run every loop iteration, even while paused or in a menu.
- **`Input/`** abstracts controllers behind `IInputBackend`/`IGamepad`:
  - `SdlInput` is the primary backend and `RaylibInput` the fallback when SDL3 fails to load.
  - `InputManager` maps settings bindings to `InputAction`s per player (the keyboard is always player 1) and handles rumble. `InputAction` lists the game buttons (Right to `R`, same order as `Button`) before the hotkeys; L/R default to A/S and the shoulders, and `ControlsScreen` dedupes a binding among game buttons and among hotkeys separately, so R and FastForward share the right shoulder.
  - Pad bindings are by **position** (`PadInput.South/East/...`), not by printed label. Labels come from `GamepadKind`. Menu confirm/cancel swap on Nintendo pads.
  - `ControllerMapping` and `MappingRecorder` write SDL mapping strings to `gamecontrollerdb.txt` next to `settings.json`.
- **`Settings`** is JSON in the per-OS settings directory. Fields added there must also be handled in `Normalize()`/`RestoreDefaults`. Command-line `Options` override settings for a single run only (`--gba-bios` over `Settings.GbaBiosPath`, shown in Settings > GBA BIOS, whose file browser lists every file).
- **`LinkRules`** (tested in `LinkRulesTests`): the link cable (local, host, join) takes GB and GBA games, a local
  partner must be the same console (`PartnerProblem`), and a link survives loading a game only for the same console
  (`LinkSurvivesLoad`; an online GBA match keeps no link across a game change). GBA games play online only with the same
  game: `OnlineGameProblem(ownFamily, ownSha1, theirGame)` gives the reason (the server's `GameInfo` has no console),
  `OnlineMenus` (`gameProblem`) turns off Challenge and Accept with it, and such a challenge is declined at once.
  `StartOnlineMatch` sets `RequireMirroring`. Of GBA games, only Pokémon Emerald has a result tracker.
- **`Ui/`** is an immediate-mode menu toolkit:
  - `MenuSystem` keeps a stack of `MenuScreen`s built from `MenuItem`s (Label/Value/Hint/Enabled/Activate/Adjust).
  - `UiInput` merges keyboard, mouse and every controller.
  - Specialized screens (file browser, controls, controllers, mapping wizard, text input) subclass `MenuScreen` and override `HandleInput`.
  - `UiInput.LastInputWasPad` picks between keyboard and controller help, and shows `OnScreenKeyboard` in text fields and the chat.
- **`Platform/SteamOs`** detects Gaming Mode (gamescope), which starts fullscreen through `_fullscreenOverride`, never saved. Off Windows, SIGTERM, SIGINT and SIGHUP end the main loop normally, so saves are written. `Ui/Places` is the file browser's top level off Windows.
- **`Video/`** holds:
  - `GameView`: a texture plus a `FrameBlender` per displayed console.
  - `VideoEffects`: a GLSL 3.30 shader for scanlines/LCD/CRT that falls back to unfiltered output if compilation fails.

- **`Online/`** is the desktop's AcidBoy Online UI; the client itself is in `AcidBoy.Online.Client`:
  - `OnlineClient` handles sign-in, tokens, the SignalR lobby hub and REST calls. It mirrors the lobby for the menus and is used from the main thread only.
  - Servers: `Settings.OnlineServers` (`SavedServer`: URL, name, protected refresh token) and `OnlineCurrentServer`; there is no default server. `SetServer` switches without revoking, and `RefreshTokenChanged` carries the server's `Uri`. `--server` saves only if it matches a saved server.
  - Background work posts results through `Poll()`, which runs every frame next to `PollNetworkLink`.
  - `Version` counts changes, and `LiveMenuScreen` rebuilds its items when it changes.
  - Test hooks in the constructor take an HTTP handler, a relay connector and hub transport options.
  - `OAuthLoopback` does the browser sign-in: a loopback TCP listener plus PKCE.
  - On `MatchReady`, `DesktopApp.StartOnlineMatch` builds a `NetworkLink.Connect` over `OpenRelayAsync`, a `WebSocketStream`.
  - **`Games/`** (in `AcidBoy.Online.Client`) holds the result trackers, picked by `GameResultTrackers.For(IGameMedia, isHost)` (Game Boy games by header title):
    - `GameResultTracker` is the base class. It turns this console's "I won" into host/guest payloads so both players' reports are byte-identical. Results are `Battle` (a round) or `Set`.
    - `RoundCounterTracker` handles games with per-side win counters: Tetris and Dr. Mario.
    - `PokemonTracker` handles battles and trades, with names from `PokemonNames`.
    - `PokemonGen3Tracker` does the same for Pokémon Emerald (English, `BPEE`; key `pokemon-gen3`): link battles by
      `gBattleTypeFlags`/`gBattleOutcome`, trades by the two Pokémon swapping places, decrypting the party data (`Gen3Mon`).
    - Memory is read through `IMemoryInspector.Peek` (on the Game Boy, `Bus.Peek`: WRAM banks and HRAM).
    - Addresses come from public disassemblies, which are cited in each tracker.
  - **Adding a game:** dump RAM with F9 (Debug builds), compare dumps with `--ram-diff`, add a tracker and its key in `GameKeys`, then add tests that drive the memory through the game's states (`VersusTrackerTests`).
- `NetworkLink` works over any `Stream`. Disposing closes the stream on a background task, because a WebSocket close waits for the server.

### Server (`src/server`)

- **`AcidBoy.Online.Contracts`** holds the DTOs and the `LobbyServer`/`LobbyClient` hub method names.
  - The desktop references it, so wire changes affect both sides.
  - `OnlineProtocol.Version`: the emulator checks it against `GET /info` (`ServerInfoDto`) before adding a server and before every sign-in. Bump it when the online wire format changes.
- **`AcidBoy.Server`** is ASP.NET Core:
  - **Auth:** `TokenService` issues a JWT (15 min) plus a rotating hashed refresh token. `OAuthSetup` runs the providers, `/auth/{provider}/start`, `/auth/complete` and `/auth/token`; `IsAllowedRedirect` accepts loopback http and exactly `OnlineProtocol.AppRedirectUri`. `/auth/dev` works only with `Auth:EnableDevLogin`.
  - **Passwords:** `Auth/PasswordAuth.cs` (`PasswordAccounts`, `PasswordCredential` entity, identity `local:<name>`) behind `Auth:Passwords:Enabled`: `/auth/password/register`, `/login`, `/change`, rate limited per IP, with lockout. The admin login page posts to `/admin/login/password`.
  - **Self-hosting:** `SelfHosting.cs` maps `/info`, `/health` and `/alive`, and reads `Server`, `ReverseProxy` and `DataProtection:KeysPath`. `src/server/Dockerfile` (built from the repo root), `deploy/docker` (compose with Caddy), `deploy/systemd`; `.github/workflows/server.yml` publishes the GHCR image (`edge` from main) and, called by `release.yml`, the versioned image and release archives. Guide: `docs/server/self-hosting.md`.
  - **`LobbyState`:** a singleton holding in-memory presence, channels, rooms, chat and challenges, behind one lock. Hub messages are sent after the lock is released. A join sends `EnteringLobby` and adds the connections to the group before taking the member list, then sends that list as `LobbyEntered` (the reply can overtake events in the .NET client); `OnlineClient` applies member events that arrive between the two on top of `LobbyEntered`'s list.
  - **`LobbyHub`:** SignalR at `/hubs/lobby`. Users are identified by the JWT `sub` claim.
  - **`LinkRelay`:** `/relay/{matchId}?ticket=` pairs two WebSockets and copies frames unchanged.
    - It ends the match as Clean (a 1-byte `Bye` came before the close), Disconnect, Timeout or NeverConnected.
    - `Expect` ends matches nobody connected to.
  - **`RelayTickets`:** single-use HMAC tickets that expire after 30 s.
  - **`MatchService`/`FriendService`:** EF Core over PostgreSQL. Migrations live in `Data/Migrations`.
    - **Outcomes:** `MatchService.UpdateOutcomeAsync` runs after every report and at the match's end. Only verified results count. A `Set` decides the match at once; otherwise the majority of rounds decides it when the match ends.
    - **Records:** `PlayerGameRecord` rows are rebuilt from decided matches, which keeps them idempotent.
    - **Leaderboards:** `LeaderboardService` reads the records and caches them, with a version per game so new results show at once.
- **Admin dashboard (`Admin/`)** is Blazor Server, hosted in an `app.Map("/admin", …)` branch with its own routing, authentication, authorization and antiforgery:
  - **Sign-in:** GitHub only, through `/admin/login/github` and `/admin/signin-complete`. That flow checks the claim issuer is `github`, then issues the `AdminCookie` cookie, which is limited to `/admin`.
  - **Schemes:** `AdminSetup.Scheme` is a policy scheme that forwards to the cookie. Tests swap in `TestAdminHandler` through its `ForwardDefaultSelector`.
  - **Policies:** `Moderator` and `Admin`. `StaffRoleHandler` reads the role from the database on each check.
  - **Bootstrap:** `Admin:Bootstrap` lists `github:<id>` identities that are always Admins.
  - **`AdminService`:** every query and action goes through it. Each one calls `ActorAsync`, which clears the change tracker and re-checks the role, because a circuit outlives role changes. Each change writes an `AuditEntry`.
  - **Enforcement:** bans go through `ModerationCache` (checked in JwtBearer `OnTokenValidated`), `TokenService.RevokeAllAsync`, `LinkRelay.EndMatchesFor` (`MatchEndReason.Moderated`) and `LobbyState.DisconnectAccountAsync`. Mutes and kicks also live in `LobbyState`. Players see `LobbyClient.Notice` messages.
  - **Pages** derive from `AdminPage`, which wraps actions in `RunAsync` and runs timer refreshes in `RefreshAsync`, one database operation at a time.
  - **Styles:** Tailwind v4 through the standalone CLI in the `AcidBoyTailwind` MSBuild target. The version and SHA-256 are pinned in the csproj, and the output `wwwroot/admin.css` is gitignored. Skip the step with `-p:AcidBoySkipTailwind=true`.
- **Aspire:** `AcidBoy.AppHost` (Aspire 13.6, the release line on net10) runs a persistent PostgreSQL 17 container (volume `acidboy-aspire-db`, generated password in the AppHost's user secrets) and the server, passing the database as `ConnectionStrings:AcidBoy`. `AcidBoy.ServiceDefaults` adds OpenTelemetry (exported only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set) and service discovery; health checks stay in `SelfHosting`. `Program.cs` calls `AddServiceDefaults` and `EnrichNpgsqlDbContext` (retries and its health check off: the services use their own transactions, and `DatabaseHealthCheck` covers the database). The `Dockerfile` copies the ServiceDefaults project too.
- Server tests use `ServerFixture`: a Testcontainers Postgres plus `WebApplicationFactory`, with SignalR over long polling. `[DockerFact]` skips them without Docker.
- `LiveServerTests` run only when `ACIDBOY_SERVER_URL` is set.

### Website (`site`)

- Astro + Starlight. The landing page is `src/pages/index.astro` (styles in `src/styles/landing.css`, LCD and theme toggle in `src/scripts/landing.js`); the docs theme is `src/styles/docs.css`.
- `scripts/sync-docs.mjs` generates `src/content/docs/docs/` from `docs/` and `public/media/` from the repo's `public/` (both gitignored). Edit `docs/`, not the copies; add new pages to the `sidebar` in `astro.config.mjs`.
- Mermaid blocks render in the browser through the `Footer` override (`src/components/DocsFooter.astro`). The landing page and docs share Starlight's `starlight-theme` localStorage key.
- `.github/workflows/pages.yml` deploys `site/` to GitHub Pages on pushes to `main` that touch `site/`, `docs/` or `public/`. It passes `SITE_URL`/`SITE_BASE` from `configure-pages`, so links must use the base (`import.meta.env.BASE_URL`, or `base` in `sync-docs.mjs`), never a bare `/`.

### Tests (`tests/AcidBoy.Tests`)

- Game Boy core tests live in `GB/` (namespace `AcidBoy.Tests.GB`), Game Boy Advance core tests in `GBA/` (`AcidBoy.Tests.GBA`, with `GbaTestRoms`, `ArmAsm` and `TestArmBus`), tests of the shared client code in `Client/` (`AcidBoy.Tests.Client`) and desktop tests in `Desktop/` (`AcidBoy.Tests.Desktop`); shared helpers (`TestRoms`, `DuplexStream`) stay at the root. Put new test classes in the matching folder: `.github/workflows/tests.yml` runs only the groups a pull request touches, using those namespaces.

- `TestRoms.Create(cartridgeType, romBanks, ..., program:)` builds synthetic ROMs with a valid header. Each bank's first byte is its number, and `program` is placed at 0x100. Most core tests run tiny hand-assembled programs this way.
- Desktop logic is tested through fakes: `FakeBackend`/`FakePad` for input, and loopback `NetworkLink`s bound to `IPAddress.Loopback`. Keep network tests on loopback so they don't trigger firewall prompts.

## Conventions

- Keep `README.md` in sync when adding user-visible features. It holds the status table, controls, CLI options, layout and known limitations.
- The project is a git repository hosted at github.com/tavobarrientos/AcidBoy.

# Game Boy Advance core

`src/AcidBoy.GBA` (namespace `AcidBoy.GBA`) is the Game Boy Advance core. It is being built in phases:

- **Phase 3 (in progress):** the ARM7TDMI CPU and the system around it.
- **Later:** video, audio and saves.

Until the core can play games it is **not** registered in `Emulators.Default`, and the apps refuse `.gba` files. Only the desktop's `--experimental-gba` option loads it, for development.

> This page describes the contracts the phase-3 work is built on. It grows as the parts land.

## Contracts

| Type | Role |
|---|---|
| `IArmBus` | What the CPU sees. 8-, 16- and 32-bit reads and writes take an `Access` (non-sequential, sequential, code). The bus charges each access's waitstates, so the CPU only reports internal cycles (`Idle`). It also gives `IrqLine` (IME and IE & IF), `WakeLine` (IE & IF, which ends a halt), and `IdleUntilNextEvent` for a halted CPU. |
| `ISwiHandler` | High-level emulation of BIOS calls. When the CPU has a handler, it offers it each SWI first. If the handler returns false, the CPU takes the exception to 0x08. |
| `Arm7Tdmi` | The CPU. Its public surface: `R`, `Cpsr`, `Spsr`, `Mode`, `Thumb`, `ExecutingAddress`, `Halted`, `SwiHandler`, `SetBankedRegister` and `GetBankedRegister`, `Branch` and `Step`. |
| `Scheduler` | The 16.78 MHz clock (`Now`) and one slot per `EventId`. The bus advances it, and components schedule their next event instead of being ticked. Handlers get how late they run, so periodic events reschedule without drift. |
| `IoRegisters` | The IO area as 16-bit registers that components register handlers for. A byte write arrives as a masked halfword write. Registers nobody owns behave like plain memory. |
| `InterruptController` | IE, IF (write 1 to clear), IME, POSTFLG and HALTCNT. Components call `Request`. A HALTCNT write raises `HaltRequested`. |
| `GbaCore` / `GbaCartridge` / `GameBoyAdvance` | The facade: `IEmulatorCore`, `IGameMedia` and `IEmulator` (240x160 at about 59.73 fps, 280,896 cycles per frame). |

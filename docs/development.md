# Development guide

## Repository layout

```text
AcidBoy/
├── AcidBoy.slnx                      Solution
├── Directory.Build.props             net10.0, C# latest, nullable and implicit usings for every project
├── dotnet-tools.json                 dotnet-ef (restore with `dotnet tool restore`)
│
├── src/
│   ├── AcidBoy.Core/                 The emulator itself: no dependencies, platform independent
│   │   ├── Cpu.cs  Bus.cs  Ppu.cs    CPU, memory bus (drives all timing), picture processor
│   │   ├── Timer.cs  Joypad.cs  Serial.cs  Interrupts.cs
│   │   ├── GameBoy.cs                Entry point: RunFrame() / RunDots()
│   │   ├── Audio/                    APU and its four channels
│   │   ├── Cartridges/               Header, ROM only, MBC1, MBC3 (+ RealTimeClock), MBC5
│   │   ├── Hardware/                 HardwareModel: DMG, MGB, CGB, AGB, SGB, SGB2
│   │   ├── Link/                     ISerialLink and the in-process LocalLink
│   │   └── Sgb/                      Super Game Boy packets, commands, colorization, border
│   │
│   ├── AcidBoy.Desktop/              The `acidboy` app (Raylib + SDL3)
│   │   ├── DesktopApp.cs             Main loop, pacing, menus, hotkeys, link modes
│   │   ├── EmulatorSession.cs        One loaded ROM and its .sav file
│   │   ├── Program.cs  Options.cs    Command line and headless runner
│   │   ├── Settings.cs               settings.json
│   │   ├── AudioOutput.cs            Audio stream; paces the emulation
│   │   ├── Assets/                   App icon
│   │   ├── Input/                    SDL3 / Raylib backends, InputManager, controller mapping
│   │   ├── Link/                     NetworkLink: lockstep link cable over TCP or the relay
│   │   ├── Online/                   OnlineClient, OAuthLoopback, OnlineMenus, ChatOverlay
│   │   │   └── Games/                Win-detection trackers, Pokémon names, RAM dumps
│   │   ├── Ui/                       Menu toolkit, file browser, controls and controller screens
│   │   └── Video/                    Shader filters, frame blending, GameView
│   │
│   └── server/
│       ├── docker-compose.yml        PostgreSQL for development
│       ├── AcidBoy.Online.Contracts/ DTOs, hub method names, GameKeys (shared with the emulator)
│       └── AcidBoy.Server/           ASP.NET Core
│           ├── Program.cs            Startup and wiring
│           ├── ApiEndpoints.cs       REST API
│           ├── Admin/                Staff dashboard (Blazor Server + Tailwind CSS)
│           ├── Auth/                 OAuth, JWT and refresh tokens, moderation checks
│           ├── Data/                 EF Core model and Migrations/
│           ├── Lobby/                SignalR hub, in-memory lobby state, friends
│           ├── Matches/              Match outcomes and leaderboards
│           ├── Relay/                WebSocket link relay and its tickets
│           └── wwwroot/              Dashboard CSS (generated), logo, favicon
│
├── tests/
│   ├── AcidBoy.Tests/                Core and desktop tests (xUnit)
│   └── AcidBoy.Server.Tests/         Server integration tests (Testcontainers PostgreSQL)
│
├── docs/                             This documentation
└── public/                           Logo, README banners, screenshots, social preview
```

## Building and testing

```sh
dotnet build AcidBoy.slnx
dotnet test tests/AcidBoy.Tests
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~NetworkLinkTests"
dotnet test tests/AcidBoy.Server.Tests
ACIDBOY_SERVER_URL=http://localhost:5280 dotnet test tests/AcidBoy.Server.Tests --filter "FullyQualifiedName~LiveServer"
```

| Suite | How it works |
|---|---|
| `AcidBoy.Tests` | Synthetic ROMs from `TestRoms.Create(...)` with hand-assembled programs at 0x100. Fakes for input (`FakeBackend`/`FakePad`). Network links over loopback TCP or an in-memory `DuplexStream`; keep network tests on loopback so they don't trigger firewall prompts |
| `AcidBoy.Server.Tests` | One PostgreSQL container (Testcontainers) and an in-memory server (`WebApplicationFactory`) shared by the tests (`ServerFixture`). SignalR over long polling. `[DockerFact]` skips them without Docker. `TestAdminHandler` stands in for the GitHub sign-in to the dashboard |
| Live test | `LiveServerTests` runs two real `OnlineClient`s over real WebSockets against a running server |

Test ROMs (Blargg, Mooneye, dmg-acid2, cgb-acid2) are not in the repository. Run them headless:
`acidboy rom.gb --headless`. Note that `dmg-acid2` matches its reference image only with `--gray`.

Running the desktop app, or tests that touch `Settings`, writes to the real settings folder.

## Conventions

- **No console-type checks in the core.** Every difference goes through `HardwareModel` capabilities.
- **Settings:** new fields in `Settings` must be handled in `Normalize()` and `RestoreDefaults()`.
- **Link protocol:** bump `NetworkLink.ProtocolVersion` whenever the wire format changes.
- **Contracts:** wire changes in `AcidBoy.Online.Contracts` affect both the server and the emulator; ship them together.
- **Packages stay on 10.x** (the projects target `net10.0`; the newest releases target net11).
- **Docs:** keep `README.md` and these docs in sync when adding user-visible features.
- **Secrets:** never in `appsettings.json`. Use user-secrets or environment variables.

## Extending

| To add | Do this |
|---|---|
| A cartridge mapper | Subclass `Cartridge`, register its type codes in `Cartridge.Load`. Override `RequiresTick`/`Tick` for hardware with its own clock and `ExportSaveData`/`ImportSaveData` for battery state beyond plain RAM |
| A hardware model | Derive from `HardwareModel` (or `DmgModel`/`CgbModel`); `Validate()` checks consistency |
| A game for win detection | See [Win detection › Adding a game](emulator/win-detection.md#adding-a-game) |
| A REST endpoint | `ApiEndpoints.cs` (or `Auth/`), DTOs in the contracts project, a test in `AcidBoy.Server.Tests` |
| A lobby feature | A constant in `LobbyServer`/`LobbyClient`, a method on `LobbyHub` delegating to `LobbyState`, handling in `OnlineClient` |
| A database change | Edit `Data/Entities.cs` and `AcidBoyDb`, then `dotnet ef migrations add <Name> --project src/server/AcidBoy.Server --output-dir Data/Migrations` |
| A dashboard page | A Razor component in `Admin/Components/Pages` deriving from `AdminPage`, its queries in `AdminService` (call `ActorAsync` first), a link in `AdminLayout`. Use Tailwind classes; the CSS rebuilds on the next build |
| An online menu screen | A `LiveMenuScreen` in `OnlineMenus`, fed by an `OnlineClient` call that posts its result through `Poll()` |

## Architecture notes worth knowing

- **Main-thread rule:** the emulator's `OnlineClient` and `NetworkLink` are used from the main thread.
  Background threads only post work (`Poll()`), except that `NetworkLink`'s read thread may apply
  link transfers under its `_emulation` lock.
- **Lobby state:** the server's `LobbyState` uses one lock and sends SignalR messages only after releasing it.
- **Dashboard database use:** dashboard pages keep one `DbContext` for their lifetime, so `AdminService` clears the
  change tracker on every call (fresh roles, no stale entities). `AdminPage` serializes a page's database work.
- **Results:** result payloads are compared as stored (PostgreSQL normalizes jsonb), so both emulators
  must serialize the same values in the same order; the tracker base class takes care of that.

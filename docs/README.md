<img src="../public/logo.png" alt="AcidBoy logo" width="96" align="right">

# AcidBoy documentation

AcidBoy is a Game Boy / Game Boy Color emulator written in C# (.NET 10). AcidBoy Online adds
accounts, lobbies, chat and link-cable play over the internet, with an admin dashboard for the
people who run the server.

```mermaid
flowchart LR
    subgraph PC1["Player 1's PC"]
        E1["AcidBoy emulator<br/>(AcidBoy.Desktop on<br/>AcidBoy.Client + AcidBoy.GB)"]
    end
    subgraph PC2["Player 2's PC"]
        E2["AcidBoy emulator"]
    end
    subgraph Server["AcidBoy server (ASP.NET Core)"]
        API["REST API<br/>/auth, /me, /leaderboards"]
        Hub["Lobby hub (SignalR)<br/>/hubs/lobby"]
        Relay["Link relay (WebSocket)<br/>/relay/{matchId}"]
        Admin["Admin dashboard (Blazor)<br/>/admin"]
    end
    DB[(PostgreSQL)]
    GH["GitHub / Discord / Google<br/>(OAuth)"]
    Staff["Staff browser"]

    E1 -- HTTPS --> API
    E2 -- HTTPS --> API
    E1 <-- WebSocket --> Hub
    E2 <-- WebSocket --> Hub
    E1 <-- "link cable bytes" --> Relay
    Relay <-- "link cable bytes" --> E2
    Staff -- HTTPS --> Admin
    API --- DB
    Hub --- DB
    Relay --- DB
    Admin --- DB
    API -. sign-in .-> GH
    Admin -. sign-in .-> GH
```

## Contents

| | Page | What it covers |
|---|---|---|
| Start here | [Getting started](getting-started.md) | Build, run, test; set up a local server with sign-in and two linked emulators |
| Emulator | [Emulator core](emulator/core.md) | The facade and the factory that picks a core; the Game Boy core's CPU, bus timing, PPU, APU, hardware models, Super Game Boy, cartridges and saves |
| | [Game Boy Advance core](emulator/gba-core.md) | The GBA core: the ARM7TDMI CPU, scheduler, bus timings, IO table, HLE BIOS, system components, the renderer, sound (PSG, Direct Sound, the mixer), save chips and `.sav` files, the GPIO port and real-time clock, what is missing, the test ROMs and games |
| | [Desktop app](emulator/desktop-app.md) | Window, main loop, menus, settings, controls, controllers, video effects, command line |
| | [SteamOS and Steam Deck](emulator/steamos.md) | Installing the AppImage, playing from Gaming Mode, Deck controls, settings, online sign-in |
| | [Save states](emulator/save-states.md) | Slots, auto resume, the battery save backup, when states are off, compatibility and the file format |
| | [Mobile app](emulator/mobile-app.md) | The Android and iOS app: library, touch controls, controllers, link cable, AcidBoy Online, saves, how it's built |
| | [Mobile skins](emulator/mobile-skins.md) | Choosing and importing skins for the play screen, and the skin pack format |
| | [Link cable](emulator/link-cable.md) | Local and network link, the lockstep and the wire protocol (version 5) |
| | [Online client](emulator/online-client.md) | Servers, sign-in, lobby, chat, challenges, friends, match history, records and leaderboards in the emulator (desktop and phones) |
| | [Win detection](emulator/win-detection.md) | Result trackers for Tetris, Dr. Mario and Pokémon, and how to add a game |
| Game server | [Server overview](server/overview.md) | Components, configuration, deployment |
| | [Authentication](server/authentication.md) | OAuth for the desktop app (loopback + PKCE) and the phone app (`acidboy://` + PKCE), passwords, tokens, the dev login, bans |
| | [REST API](server/api.md) | Every HTTP endpoint and its data |
| | [Lobby hub](server/lobby-hub.md) | The real-time lobby: presence, channels, rooms, chat, challenges |
| | [Link relay](server/relay.md) | How two emulators' link cables are joined through the server |
| | [Data model and results](server/data-model.md) | Database tables, match outcomes, records, leaderboards |
| | [Running your own server](server/self-hosting.md) | Docker with automatic HTTPS, or systemd; sign-in options, the first admin, backups |
| Admin panel | [Admin dashboard](admin/dashboard.md) | Access, the first admin, password accounts, roles |
| | [Dashboard pages](admin/pages.md) | A tour of every page, with screenshots |
| | [Moderation](admin/moderation.md) | Kick, mute and ban, their effects on the player, the audit log |
| | [How it's built](admin/implementation.md) | Hosting, the service layer, enforcement, Tailwind styling, layout and themes |
| Contributing | [Development guide](development.md) | Repository layout, tests, conventions and how to extend each part |
| | [Troubleshooting](troubleshooting.md) | Common problems and how to diagnose them |

## Projects at a glance

| Project | Path | Role |
|---|---|---|
| `AcidBoy.Core` | `src/AcidBoy.Core` | The facade: the interfaces every emulator core implements and the factory that picks one for a ROM; no dependencies |
| `AcidBoy.GB` | `src/AcidBoy.GB` | The Game Boy core (DMG, CGB, SGB and the other models); platform independent, depends only on the facade |
| `AcidBoy.GBA` | `src/AcidBoy.GBA` | The Game Boy Advance core (CPU, system, video, sound, saves, clock); depends only on the facade |
| `AcidBoy.Client` | `src/AcidBoy.Client` | Shared by the desktop and mobile apps: sessions and saves, game library, emulation thread, audio buffer, frame blending, palettes, mobile skin packs |
| `AcidBoy.Online.Client` | `src/AcidBoy.Online.Client` | AcidBoy Online for both apps: `OnlineClient` (sign-in, lobby hub, REST, relay), PKCE, result trackers |
| `AcidBoy.Desktop` | `src/AcidBoy.Desktop` | The `acidboy` app: window, audio, input, menus, link cable, AcidBoy Online menus and chat |
| `AcidBoy.Mobile` | `src/AcidBoy.Mobile` | The Android and iOS app (.NET MAUI + SkiaSharp), with AcidBoy Online pages |
| `AcidBoy.Online.Contracts` | `src/server/AcidBoy.Online.Contracts` | Data types and hub method names shared by the server and the emulator |
| `AcidBoy.Server` | `src/server/AcidBoy.Server` | The game server: auth, lobby, relay, results, admin dashboard |
| `AcidBoy.Tests` | `tests/AcidBoy.Tests` | Game Boy core, Game Boy Advance core, desktop and shared client tests |
| `AcidBoy.Server.Tests` | `tests/AcidBoy.Server.Tests` | Server integration tests (PostgreSQL in Docker) |

How the projects depend on each other (arrows point at what a project references):

```mermaid
flowchart TB
    subgraph ui["src/ui"]
        Desktop["AcidBoy.Desktop<br/>Raylib + SDL3"]
        Mobile["AcidBoy.Mobile<br/>.NET MAUI + SkiaSharp"]
    end
    subgraph infra["src/infra"]
        Online["AcidBoy.Online.Client<br/>online client + SignalR"]
        Client["AcidBoy.Client<br/>shared app code, no packages"]
        GB["AcidBoy.GB<br/>the Game Boy core"]
        GBA["AcidBoy.GBA<br/>the GBA core"]
        Core["AcidBoy.Core<br/>the facade, no dependencies"]
    end
    subgraph server["src/server"]
        Contracts["AcidBoy.Online.Contracts"]
        Server["AcidBoy.Server"]
    end
    Desktop --> Online
    Mobile --> Online
    Desktop --> Client
    Mobile --> Client
    Online --> Client
    Online --> Contracts
    Client --> GB
    Client --> GBA
    Client --> Core
    GB --> Core
    GBA --> Core
    Server --> Contracts
```

`AcidBoy.Core` is the facade the apps talk to: `IEmulator`, `IGameMedia`, `Button`, `EmulatorOptions` and an
`EmulatorFactory` that hands a ROM to the first `IEmulatorCore` that recognizes it. Each console is a core behind it;
`AcidBoy.Client` composes the factory both apps use: `Emulators.Default` has `AcidBoy.GB`, the Game Boy core, and
`AcidBoy.GBA`, the Game Boy Advance core. The link cable works on any console with a link port (Core's
`ILinkPort`), with both ends the same family. The online result trackers still read the Game Boy core directly, so
they stay Game Boy-only.

`AcidBoy.Client` holds everything the two apps share that needs no platform code. The desktop uses its session,
audio buffer, frame blending, palettes, filter and model definitions. The mobile app uses all of those plus the
emulation thread (`EmulatorHost`), the game library with its name and box-art lookup (`GameLibrary`,
`GameDatabase`) and the skin packs for its play screen (`Skins/`).

`AcidBoy.Online.Client` is the emulator's side of AcidBoy Online, kept apart because it needs the SignalR client
package: `OnlineClient`, the PKCE sign-in helper behind `IOAuthBrowser` (a loopback listener on the desktop, the
system web authenticator on phones) and the result trackers. Each app adds only its own screens on top.

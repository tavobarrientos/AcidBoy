# Development guide

## Repository layout

```text
AcidBoy/
├── AcidBoy.slnx                      Solution
├── Directory.Build.props             net10.0, C# latest, nullable and implicit usings for every project
├── dotnet-tools.json                 dotnet-ef (restore with `dotnet tool restore`)
│
├── src/
│   ├── AcidBoy.Core/                 The facade: IEmulatorCore, EmulatorFactory, IEmulator, IGameMedia, Button,
│   │                                 EmulatorOptions, capability interfaces; no dependencies
│   │
│   ├── AcidBoy.GB/                   The Game Boy core: depends only on the facade, platform independent
│   │   ├── GameBoyCore.cs            IEmulatorCore: recognizes, loads and creates Game Boy games
│   │   ├── Cpu.cs  Bus.cs  Ppu.cs    CPU, memory bus (drives all timing), picture processor
│   │   ├── Timer.cs  Joypad.cs  Serial.cs  Interrupts.cs
│   │   ├── GameBoy.cs                Entry point: RunFrame() / RunDots()
│   │   ├── Audio/                    APU and its four channels
│   │   ├── Cartridges/               Header, ROM only, MBC1, MBC3 (+ RealTimeClock), MBC5
│   │   ├── Hardware/                 HardwareModel: DMG, MGB, CGB, AGB, SGB, SGB2
│   │   ├── Link/                     the in-process LocalLink (any ILinkPort)
│   │   └── Sgb/                      Super Game Boy packets, commands, colorization, border
│   │
│   ├── AcidBoy.GBA/                  The Game Boy Advance core: depends only on the facade
│   │   ├── GbaCore.cs  GbaCartridge.cs  GameBoyAdvance.cs   IEmulatorCore, IGameMedia, IEmulator
│   │   ├── IArmBus.cs  GbaBus.cs     The CPU's view of memory; the memory map and its waitstates
│   │   ├── Scheduler.cs              The cycle clock and its events (drives all timing)
│   │   ├── IoRegisters.cs            The IO registers' handler table
│   │   ├── InterruptController.cs  Timers.cs  Dma.cs  Keypad.cs  Lcd.cs
│   │   ├── Arm7Tdmi.cs  Cpu/         The ARM7TDMI: registers, pipeline, ARM and Thumb decode tables, ALU
│   │   └── Bios/                     HLE BIOS image and SWIs, BIOS math, real-BIOS loading
│   │
│   ├── AcidBoy.Client/               Shared by the desktop and mobile apps (no packages)
│   │   ├── Emulators.cs              Emulators.Default (the Game Boy and GBA cores)
│   │   ├── GbaBiosFile.cs            The optional GBA BIOS file: size check, fallback to the built-in BIOS
│   │   ├── EmulatorSession.cs        One loaded ROM and its .sav file
│   │   ├── GameLibrary.cs            The mobile app's games: ROM copies, saves, library.json
│   │   ├── EmulatorHost.cs           Runs a session on its own thread, paced by audio; links a second game or a NetworkLink
│   │   ├── Link/                     NetworkLink (lockstep over any stream), LinkStepping, LinkDiscovery, PacketStream
│   │   ├── Skins/                    Mobile skin packs: SkinParser, SkinPack (safe unzip), SkinStore, SkinPlacement, SkinChoice
│   │   └── AudioRingBuffer.cs  FrameBlender.cs  DmgPalettes.cs
│   │
│   ├── AcidBoy.Online.Client/        AcidBoy Online for both apps (SignalR client)
│   │   ├── OnlineClient.cs           Sign-in, tokens, lobby hub, REST, relay
│   │   ├── OAuthBrowser.cs           IOAuthBrowser and OAuthRequest (PKCE, start URL)
│   │   ├── MatchResults.cs           Describes reported results
│   │   └── Games/                    Win-detection trackers, Pokémon names
│   │
│   ├── AcidBoy.Desktop/              The `acidboy` app (Raylib + SDL3)
│   │   ├── DesktopApp.cs             Main loop, pacing, menus, hotkeys, link modes
│   │   ├── Program.cs  Options.cs    Command line and headless runner
│   │   ├── Settings.cs               settings.json
│   │   ├── AudioOutput.cs            Audio stream; paces the emulation
│   │   ├── Assets/                   App icon
│   │   ├── Input/                    SDL3 / Raylib backends, InputManager, controller mapping
│   │   ├── Online/                   OAuthLoopback, OnlineMenus, ChatOverlay
│   │   │   └── Games/                RAM dumps (for writing trackers)
│   │   ├── Ui/                       Menu toolkit, file browser, controls and controller screens
│   │   └── Video/                    Shader filters, GameView
│   │
│   ├── AcidBoy.Mobile/               The Android and iOS app (.NET MAUI + SkiaSharp)
│   │   ├── Pages/                    Library, play, link, settings, skins and online pages
│   │   ├── Game/                     Touch controls, controller hub, audio sink interface, fullscreen
│   │   │   ├── Link/                 LinkManager, IBleLink (Bluetooth LE contract), multicast lock
│   │   │   ├── Online/               OnlineService, WebAuthBrowser, OnlineMatch
│   │   │   └── Skins/                SkinManager (lists, resolves and loads skins), LoadedSkin (decoded pictures)
│   │   ├── Resources/Raw/Skins/      Built-in skin packs (skin.json + pictures), made by tools/make_builtin_skins.py
│   │   └── Platforms/                Android (activity, AudioTrack, BLE) and iOS (AVAudioEngine, GameController, CoreBluetooth)
│   │
│   └── server/
│       ├── docker-compose.yml        PostgreSQL for development (without Aspire)
│       ├── AcidBoy.AppHost/          .NET Aspire AppHost: PostgreSQL + server + dashboard for development
│       ├── AcidBoy.ServiceDefaults/  OpenTelemetry and service discovery for the server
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
│   ├── AcidBoy.Tests/                Game Boy core, GBA core, desktop and shared client tests (xUnit), in GB/, GBA/, Client/ and Desktop/
│   └── AcidBoy.Server.Tests/         Server integration tests (Testcontainers PostgreSQL)
│
├── docs/                             This documentation
├── public/                           Logo, README banners, screenshots, social preview
├── site/                             Website: landing page + docs (Astro + Starlight)
└── tools/                            make_builtin_skins.py: draws the mobile app's built-in skins
```

## Building and testing

The solution groups the projects in folders: `src/infra` (Core, GB, GBA, Client, Online.Client), `src/ui` (Desktop, Mobile), `src/server`
and `tests`. It includes the mobile app, so building all of it needs the `maui-android` workload (see
[Mobile app](#mobile-app)); without it, build or test the projects you need by path.

```sh
dotnet build AcidBoy.slnx                                  # needs the maui-android workload
dotnet build src/AcidBoy.Desktop                           # without it
dotnet test tests/AcidBoy.Tests
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~NetworkLinkTests"
dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~AcidBoy.Tests.GB."        # or .GBA. or .Client. or .Desktop.
dotnet test tests/AcidBoy.Server.Tests
ACIDBOY_SERVER_URL=http://localhost:5280 dotnet test tests/AcidBoy.Server.Tests --filter "FullyQualifiedName~LiveServer"
```

| Suite | How it works |
|---|---|
| `AcidBoy.Tests` | Synthetic ROMs from `TestRoms.Create(...)` with hand-assembled programs at 0x100; for the GBA core, `GbaTestRoms.Create(...)` with ARM code at 0x080000C0 or Thumb code at 0x080000C8 (encoded by `ArmAsm`), and CPU tests on a flat `TestArmBus`. Fakes for input (`FakeBackend`/`FakePad`). Network links over loopback TCP or an in-memory `DuplexStream`; keep network tests on loopback so they don't trigger firewall prompts |
| `AcidBoy.Server.Tests` | One PostgreSQL container (Testcontainers) and an in-memory server (`WebApplicationFactory`) shared by the tests (`ServerFixture`). SignalR over long polling. `[DockerFact]` skips them without Docker. `TestAdminHandler` stands in for the GitHub sign-in to the dashboard |
| Live test | `LiveServerTests` runs two real `OnlineClient`s over real WebSockets against a running server |

Test ROMs (Blargg, Mooneye, dmg-acid2, cgb-acid2) are not in the repository. Run them headless:
`acidboy rom.gb --headless`. Note that `dmg-acid2` matches its reference image only with `--gray`.

### Game Boy Advance test ROMs

The GBA core is in `Emulators.Default`, so `.gba` files run like Game Boy ROMs, windowed or headless
(`--experimental-gba` is still accepted and does nothing).

jsmolka's [`gba-tests`](https://github.com/jsmolka/gba-tests) (MIT) are not in the repository either. Download the
built ROMs from it (`arm/arm.gba`, `thumb/thumb.gba`, `memory/memory.gba`, `bios/bios.gba`, `nes/nes.gba`, and
`ppu/hello.gba` for the bitmap renderer) and run them headless:

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- arm.gba --headless --seconds 10 --screenshot arm.png
```

A passing run prints `jsmolka: passed` (a failing one `jsmolka: failed test N`) and stops early; all five pass with
the HLE BIOS. `--benchmark` instead runs the whole `--seconds` and prints the speed. The optional CPU vectors
(SingleStepTests/ARM7TDMI) run when `ACIDBOY_ARM_TESTS` names their folder. Details:
[Game Boy Advance core](emulator/gba-core.md#test-roms). No Nintendo BIOS, logo bytes or games go into the repository.

Running the desktop app, or tests that touch `Settings`, writes to the real settings folder.

### Tests on pull requests

`.github/workflows/tests.yml` runs on every pull request when it is opened or updated, on Linux. It runs
only the tests for the code the pull request changes:

| Changed | Tests run |
|---|---|
| `src/AcidBoy.Core` | Game Boy core, GBA core, client, desktop and server (the facade every core and app is built on) |
| `src/AcidBoy.GB` | Game Boy core, client and desktop (the shared client code and the desktop app are built on it); also server when `Link/` changes |
| `src/AcidBoy.GBA` | GBA core, client and desktop (`Emulators.Default` and both apps use it) |
| `src/AcidBoy.Client` | Client and desktop (the desktop app runs on it); also server when `Link/` changes (the server tests drive the relay link) |
| `src/AcidBoy.Online.Client` | Client, desktop and server (both apps and the server tests use the online client) |
| `src/AcidBoy.Desktop` | Desktop; also server when `Online/` changes |
| `src/server/AcidBoy.Online.Contracts` | Client, desktop and server |
| Anything else in `src/server` | Server (in Docker, like locally) |
| `tests/...` | The group the test belongs to; the shared helpers run Game Boy core, GBA core, client and desktop |
| Build files or the workflow | Everything |

Docs and website changes run no tests. The **Tests** check sums up the result. Make that one
required in branch protection, because the individual test jobs are skipped when they don't apply.
New test classes go in `tests/AcidBoy.Tests/GB/`, `GBA/`, `Client/` or `Desktop/`, because the workflow picks the groups
by namespace. The mobile app has no tests of its own (its shared code is tested in `Client/`); `mobile.yml` builds it.
`BuiltInSkinTests` (in `Client/`) reads the app's built-in skins from `src/AcidBoy.Mobile/Resources/Raw/Skins`. A
pull request that changes only those files doesn't trigger it, so run it locally:
`dotnet test tests/AcidBoy.Tests --filter "FullyQualifiedName~BuiltInSkinTests"`.

## Mobile app

`src/AcidBoy.Mobile` is a .NET MAUI app for Android and iOS (see [Mobile app](emulator/mobile-app.md) for what
it does). It is in `AcidBoy.slnx` (in the `src/ui` folder), so opening the solution in Visual Studio shows it. The CI
jobs build each project by path, so the test jobs don't need the MAUI workloads. To build the app alone:

```sh
dotnet workload install maui-android                           # once (plus maui-ios on a Mac)
dotnet build src/AcidBoy.Mobile -f net10.0-android
dotnet build src/AcidBoy.Mobile -f net10.0-android -c Release -t:Run   # install and start on a phone (Debug is too slow to play)
dotnet publish src/AcidBoy.Mobile -f net10.0-android -c Release -o out   # out/io.barrientos.acidboy-Signed.apk
dotnet build src/AcidBoy.Mobile -f net10.0-ios                  # macOS only, with Xcode; add -p:AcidBoyIosOnly=true without the Android workload
```

- **Android** needs a JDK 17 or newer and the Android SDK (Visual Studio or Android Studio installs both). Run it
  on a phone with USB debugging, or on an emulator created with the SDK's `avdmanager`. `adb devices` lists both.
  A Release build compiles everything ahead of time through LLVM for `android-arm64` and `android-x64` (see
  **Measuring speed on a phone** below), so a clean one takes about 6-7 minutes and makes an APK of about 60 MB; a
  Debug build is much quicker but too slow to play.
- **iOS** targets are added only on macOS. Running on an iPhone needs your Apple signing identity.
- **Shared code** goes in `AcidBoy.Client` when it has no platform dependencies, so it is tested with the
  desktop tests (`EmulatorSessionTests`, `GameLibraryTests`, `EmulatorHostTests`). The app's own code (pages,
  touch layout, platform audio and controllers) has no automated tests; try it on a device.
- **Skins:** the format is in [Mobile skins](emulator/mobile-skins.md).
  - **Changing the reader:** packs are read by `AcidBoy.Client/Skins` and tested in `tests/AcidBoy.Tests/Client/`
    (`SkinParserTests`, `SkinStoreTests`). A new field goes in `SkinDefinition` and `SkinParser`, with a check and a
    clear message for bad values. Bump `SkinDefinition.CurrentFormat` only when older apps would draw a pack wrongly,
    not for a field they can safely ignore.
  - **Built-in skins** are drawn by `tools/make_builtin_skins.py` (Python with Pillow) into
    `src/AcidBoy.Mobile/Resources/Raw/Skins/<id>/`, and the output is committed. After changing one, run the
    script, then `BuiltInSkinTests`, which checks every built-in pack loads with all its pictures.
  - **Adding a built-in skin:** add a function to the script and its id to `SkinManager.BuiltIn`. Built-in ids
    are reserved, so imported packs can't use them.
- **Platform code** lives in `Platforms/Android` and `Platforms/iOS`, which only build for their platform. Their
  namespaces are `AcidBoy.Mobile.Droid` and `AcidBoy.Mobile.Apple`, because `...Platforms.Android` would hide
  the `Android.*` namespaces.
- **Automation port:** build with `-p:AcidBoyAutomation=true` to drive a game from a computer (scripted play,
  repeatable checks, speed measurements). While the app runs, it listens on `127.0.0.1:5741`; `adb forward tcp:5741 tcp:5741`
  reaches it over USB. Commands about the game answer `error no game open` until one is open. It is off in normal builds, since any app on the phone could connect to it.
  `AutomationServer` (`src/AcidBoy.Client/Automation`) takes one command per line and answers `ok ...` or `error ...`:

  | Command | Does |
  |---|---|
  | `press STEP...` | Holds buttons for exact frame counts, then answers `ok frames=N`. A step is `BUTTONS:FRAMES`, with buttons `none` or `right`, `left`, `up`, `down`, `a`, `b`, `select`, `start`, `l`, `r` joined by `+` (`down:16 none:2 start:20`); the Game Boy core ignores `l` and `r`. Steps add to what the player holds, run on the emulation thread and count fast-forwarded frames, so timing doesn't depend on speed. |
  | `peek ADDR [COUNT]` | Reads work RAM or high RAM (hex address, up to 4096 bytes), between frames. |
  | `shot [SCALE]` | Returns the current picture as a base-64 PNG, scaled 1 to 4 times. |
  | `speed N` | Sets fast-forward, 1 to 16. |
  | `load PATH` | Adds the game file at `PATH` (the rest of the line) to the library and plays it, quitting any game open; its save lives in the library like any game's. Answers `ok loaded SHA1 NAME`. The app reads its own folder `/sdcard/Android/data/io.barrientos.acidboy/files/` without permissions, and `adb push` can write there. |
  | `bench SECONDS` | Runs the game as fast as it goes for 1 to 600 seconds (no pacing, the sound thrown away, the picture still drawn), then goes back to normal play, or stays paused, and answers `ok bench frames=N seconds=S fps=F speed=X`, where `X` is the speed against real time (1 is full speed). |
  | `savestate SLOT`, `loadstate SLOT` | Saves or loads a save state in the open game's slots, `SLOT` being `auto` (or 0) or 1 to 9 ([Save states](emulator/save-states.md)). Answers `ok` once the file is written or the state loaded, and `error ...` while linked or for an empty slot. |
  | `state`, `pause`, `resume`, `ping` | Status and control. `ping` answers the protocol version, 3. |

  ```sh
  dotnet build src/AcidBoy.Mobile -f net10.0-android -c Release -p:AcidBoyAutomation=true -t:Install
  adb forward tcp:5741 tcp:5741
  printf 'press down:16 none:4\npeek D35E 5\n' | nc 127.0.0.1 5741
  ```
- **Measuring speed on a phone:** use a Release build, the one players get. Release builds for Android compile
  everything ahead of time through LLVM (`RunAOTCompilation` and `EnableLLVM`, with `AndroidEnableProfiledAot`
  off), for `android-arm64` and `android-x64` only. LLVM more than doubles the cores' speed over Mono's own code
  generator; it also makes a clean Release build take several minutes. Debug
  builds use the JIT and are only for deploying quickly. With the automation port, push a ROM, load it, let it run
  into the part you want to measure, and `bench`:

  ```sh
  dotnet build src/AcidBoy.Mobile -f net10.0-android -c Release -p:AcidBoyAutomation=true -t:Run
  adb push game.gba /sdcard/Android/data/io.barrientos.acidboy/files/
  adb forward tcp:5741 tcp:5741
  printf 'load /storage/emulated/0/Android/data/io.barrientos.acidboy/files/game.gba\n' | nc 127.0.0.1 5741
  printf 'press start:2 none:600\nbench 20\n' | nc 127.0.0.1 5741    # ok bench frames=... speed=1.43
  ```

  A phone slows down as it warms up, so compare runs of the same length, one after another. The desktop's
  equivalent is `--benchmark` (above).
- **AcidBoy Online against a local server:** phones block plain `http` (Android everywhere, iOS outside the local
  network), so build with `-p:AcidBoyCleartext=true` to reach a development server such as the AppHost's
  `http://<your-pc>:5280` (the Android emulator reaches the PC at `10.0.2.2`). Password and developer sign-in work
  there; browser sign-in needs the provider's callback to reach the server, so test it against an `https` server.
  Never ship a build with this on.
- **CI:** `.github/workflows/mobile.yml` runs when the app, `AcidBoy.Client`, `AcidBoy.Online.Client`, the online
  contracts, `AcidBoy.Core` or `AcidBoy.GB` changes. It builds
  the Android APK on Linux and uploads it as the `acidboy-android` artifact, and builds the iOS app for the
  simulator on macOS. Neither is signed for a store. Release builds come from `release.yml` (below).

## Releasing

`.github/workflows/release.yml` builds every app and the server, then publishes a GitHub release. Start it from
**Actions > Release > Run workflow** with a version (`1.2.0`, or `1.2.0-rc.1` for a prerelease) and the branch or
commit to release (default `main`). The workflow:

1. Checks the version (no leading `v`; minor and patch below 100) and that tag `v<version>` doesn't exist yet,
   and pins the commit, so later pushes don't change what is built.
2. Writes the notes with `.github/scripts/release-notes.sh`: the commits since the previous `v*` tag, grouped
   by their `Area: ` subject prefix (so keep using prefixes such as `Desktop:`, `Mobile:`, `Server:`), then a
   table of downloads. Preview them locally with `bash .github/scripts/release-notes.sh 1.2.0`.
3. Builds, in parallel:

   | File | Built by |
   |---|---|
   | `AcidBoy-<v>-windows-x64.zip`, `-linux-x64.tar.gz` | `dotnet publish --self-contained -p:PublishSingleFile=true`: one `acidboy` executable next to the raylib and SDL3 libraries |
   | `AcidBoy-<v>-macos-arm64.zip`, `-macos-x64.zip` | the same, wrapped in `AcidBoy.app` (`packaging/macos/Info.plist`, ad-hoc signed, not notarized) |
   | `AcidBoy-<v>-x86_64.AppImage` | the Linux build with `packaging/linux/` and a pinned `appimagetool` (SteamOS, Steam Deck, and other x64 distributions with glibc 2.38 or newer, which Raylib needs: Ubuntu 24.04, not 22.04) |
   | `AcidBoy-<v>-android.apk` | signed with the release keystore |
   | `AcidBoy-<v>-ios-unsigned.ipa` | a Release device build with code signing off, for sideloading tools that sign it |
   | `acidboy-server-<v>-*` and `ghcr.io/<owner>/acidboy-server:<v>` | `server.yml`, called with the version: the image is also tagged `<major>.<minor>` and `latest` (not for prereleases) |

4. Only when every build has passed, creates the release with `SHA256SUMS.txt`, which makes the tag `v<version>`
   on the pinned commit.

The app versions come from the release: `-p:Version` for the desktop app and the server, and for the mobile app
`ApplicationDisplayVersion` (iOS shows only `X.Y.Z`) and `ApplicationVersion` = `major * 10000 + minor * 100 + patch`,
which Android needs to grow with every release.

**Android signing secrets.** Make the keystore once and keep it (and its passwords) somewhere safe: a lost key
means users must uninstall the app, and their saves, to install a newer one.

```sh
keytool -genkeypair -v -keystore acidboy.keystore -alias acidboy -keyalg RSA -keysize 4096 -validity 10000
base64 -w0 acidboy.keystore      # macOS: base64 -i acidboy.keystore
```

Then add these under **Settings > Secrets and variables > Actions**: `ANDROID_KEYSTORE_BASE64` (the base64
text), `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS` (`acidboy` above) and `ANDROID_KEY_PASSWORD` (the same
as the store password unless you chose another). The Android job stops with a list of whichever are missing.

A failed run creates no tag and no release, so run it again with the same version. The server image may already
have been pushed by then; the rerun replaces it.

## Website

`site/` is the project website: a landing page (`src/pages/index.astro`) and these docs, built with
[Astro](https://astro.build/) and [Starlight](https://starlight.astro.build/). It needs Node.js 22 or newer.

```sh
cd site
npm install
npm run dev        # http://localhost:4321
npm run build      # static site in site/dist
```

- **These docs are the source.** `scripts/sync-docs.mjs` runs before `dev` and `build`. It copies `docs/`
  into `src/content/docs/docs/`, takes each page's title from its first `# heading`, turns links between
  `.md` files into site links and renders ` ```mermaid ` blocks. It also copies the logo and screenshots from
  `public/`. The copies are gitignored, so edit `docs/` and `public/`, never the copies. While `npm run dev`
  is running, run `npm run sync` again to pick up changes.
- **New pages** need an entry in the `sidebar` in `astro.config.mjs`.
- **Hosting under a path** (such as GitHub Pages at `/AcidBoy/`): set `SITE_BASE=/AcidBoy` and
  `SITE_URL=https://<user>.github.io` when building.
- **Publishing:** every push to `main` that changes `site/`, `docs/` or `public/` builds the site and
  deploys it to GitHub Pages (`.github/workflows/pages.yml`, or run it by hand from the Actions tab). It
  needs **Settings > Pages > Source: GitHub Actions** once. The site is at
  `https://barrientos.io/AcidBoy/` (the account's custom domain; `tavobarrientos.github.io/AcidBoy/` redirects there).
- **Custom domain:** add the DNS record (a `CNAME` to `tavobarrientos.github.io` for a subdomain, or
  GitHub's `A`/`AAAA` records for a root domain), then enter the domain under **Settings > Pages > Custom
  domain** and enable HTTPS. The workflow reads the address from GitHub on every run, so it needs no change
  and no `CNAME` file.

## Conventions

- **No console-type checks in the Game Boy core.** Every difference goes through `HardwareModel` capabilities.
- **Apps talk to the facade.** Use `IEmulator` and the capability interfaces (`emulator is IHasBorder b`); reach for
  `AcidBoy.GB.GameBoy` only for what is Game Boy-only (link cable, online trackers, the headless test-ROM checks), and
  `AcidBoy.GBA.GameBoyAdvance` only for the headless jsmolka check.
- **Settings:** new fields in `Settings` must be handled in `Normalize()` and `RestoreDefaults()`.
- **Link protocol:** bump `NetworkLink.ProtocolVersion` whenever the wire format changes.
- **Contracts:** wire changes in `AcidBoy.Online.Contracts` affect both the server and the emulator; ship them together.
- **Packages stay on 10.x** (the projects target `net10.0`; the newest releases target net11).
- **Docs:** keep `README.md` and these docs in sync when adding user-visible features.
- **Secrets:** never in `appsettings.json`. Use user-secrets or environment variables.

## Extending

| To add | Do this |
|---|---|
| A console | A new project with an `IEmulatorCore` (and its `IEmulator`, `IGameMedia`), registered in `Emulators.Default` once it plays games (until then, test it through a factory of its own, as the tests do). The [Game Boy Advance core](emulator/gba-core.md) went that way |
| A cartridge mapper | Subclass `Cartridge`, register its type codes in `Cartridge.Load`. Override `RequiresTick`/`Tick` for hardware with its own clock and `ExportSaveData`/`ImportSaveData` for battery state beyond plain RAM |
| A hardware model | Derive from `HardwareModel` (or `DmgModel`/`CgbModel`); `Validate()` checks consistency |
| A game for win detection | See [Win detection › Adding a game](emulator/win-detection.md#adding-a-game) |
| A REST endpoint | `ApiEndpoints.cs` (or `Auth/`), DTOs in the contracts project, a test in `AcidBoy.Server.Tests` |
| A lobby feature | A constant in `LobbyServer`/`LobbyClient`, a method on `LobbyHub` delegating to `LobbyState`, handling in `OnlineClient` |
| A database change | Edit `Data/Entities.cs` and `AcidBoyDb`, then `dotnet ef migrations add <Name> --project src/server/AcidBoy.Server --output-dir Data/Migrations` |
| A dashboard page | A Razor component in `Admin/Components/Pages` deriving from `AdminPage`, its queries in `AdminService` (call `ActorAsync` first), a link in `AdminLayout`. Use Tailwind classes; the CSS rebuilds on the next build |
| An online menu screen | A `LiveMenuScreen` in `OnlineMenus`, fed by an `OnlineClient` call that posts its result through `Poll()` |

## Architecture notes worth knowing

- **Main-thread rule:** the emulator's `OnlineClient` and `NetworkLink` are used from one thread. `OnlineClient` runs
  on the desktop's main thread, or on the phone's UI thread (`OnlineService` polls it on a dispatcher timer).
  `NetworkLink` runs on the desktop's main thread, or on mobile on `EmulatorHost`'s emulation thread, under the host's
  lock; the online result tracker runs there too, as `AttachNetwork`'s frame hook.
  Background threads only post work (`Poll()`), except that `NetworkLink`'s read thread may apply
  link transfers under its `_emulation` lock.
- **Lobby state:** the server's `LobbyState` uses one lock and sends SignalR messages only after releasing it.
- **Dashboard database use:** dashboard pages keep one `DbContext` for their lifetime, so `AdminService` clears the
  change tracker on every call (fresh roles, no stale entities). `AdminPage` serializes a page's database work.
- **Results:** result payloads are compared as stored (PostgreSQL normalizes jsonb), so both emulators
  must serialize the same values in the same order; the tracker base class takes care of that.

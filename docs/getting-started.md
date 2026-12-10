# Getting started

## Requirements

| Tool | Needed for |
|---|---|
| [.NET 10 SDK](https://dotnet.microsoft.com/download) | Everything (newer SDKs work; projects target `net10.0`) |
| [Docker](https://www.docker.com/) | The server's PostgreSQL database and the server integration tests |
| A GitHub account | Real sign-in and the admin dashboard (optional for local play) |

The first build of the server downloads the Tailwind CSS CLI (about 110 MB, once per version) for
the admin dashboard's styles. Offline, add `-p:AcidBoySkipTailwind=true` (see
[How the dashboard is built › Styling](admin/implementation.md#styling)).

## Play a game

Ready-made builds for Windows, macOS, Linux and SteamOS are on the
[releases page](https://github.com/tavobarrientos/AcidBoy/releases); on a Steam Deck, follow
[SteamOS and Steam Deck](emulator/steamos.md). From the source code:

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- path/to/game.gb
```

With no ROM the menu opens; press **Ctrl+O** to browse, or drop a `.gb`/`.gbc`/`.gba` file on the window
(Game Boy, Game Boy Color and Game Boy Advance games all open the same way).
**Esc** opens the menu at any time. See [Desktop app](emulator/desktop-app.md) for controls and settings.

<table>
  <tr>
    <td align="center"><img src="../public/screenshots/file-browser.png" alt="The Open ROM file browser" width="400"><br><sub>Open ROM (Ctrl+O)</sub></td>
    <td align="center"><img src="../public/screenshots/gameplay-cgb.png" alt="A Game Boy Color game running" width="400"><br><sub>Playing</sub></td>
  </tr>
</table>

## Build and test

```sh
dotnet build src/AcidBoy.Desktop           # the desktop app (AcidBoy.slnx also builds the mobile app: needs the maui-android workload)
dotnet test tests/AcidBoy.Tests            # emulator and desktop tests
dotnet test tests/AcidBoy.Server.Tests     # server tests; need Docker (skipped without it)
```

## Run AcidBoy Online locally

### 1. Database and server

```sh
dotnet run --project src/server/AcidBoy.AppHost          # Aspire: PostgreSQL + server, dashboard opens in the browser
```

The [.NET Aspire](https://aspire.dev) AppHost starts PostgreSQL in Docker, waits for it, and runs the
server on <http://localhost:5280>. The Aspire dashboard (<http://localhost:15280>, or the login link
printed in the console) shows each resource's state, logs, traces and metrics, with links to the server
and its admin dashboard at `/admin`. Stopping the AppHost stops the server; the PostgreSQL container
and its volume (`acidboy-aspire-db`) are kept for the next run.

Without Aspire, run the database and server yourself:

```sh
docker compose -f src/server/docker-compose.yml up -d    # PostgreSQL on localhost:5432
dotnet run --project src/server/AcidBoy.Server           # http://localhost:5280
```

The server applies database migrations at startup. In Development it enables **Sign in with
Developer**, which needs only a name, so you can try everything without OAuth apps.

### 2. Two emulators

```sh
dotnet run --project src/AcidBoy.Desktop -c Release -- --server http://localhost:5280
```

Start it twice. In each window:
1. **Esc → Online... → Sign in with Developer**, each window with a different name.
2. Load a game, e.g. Pokémon Red in one window and Blue in the other.
3. **Channels... → Pokémon Gen 1**.
4. One player picks the other in the channel and chooses **Challenge to link**; the other presses **Y**.

Both link cables now go through the server. Use the games' Cable Club as on real hardware.
Afterwards, **Online → Match history** shows the match and any trade or battle result.

> Both windows share one settings file, so the window that signs in last is the account remembered
> for next time. `--server` keeps the sign-in from being saved at all, unless that server is also in
> your list under **Online > Servers**.

### A phone (optional)

The mobile app plays online too. Phones need `https` servers, so for a local server build the app with plain http
allowed (never ship this build):

```sh
dotnet build src/AcidBoy.Mobile -f net10.0-android -c Release -p:AcidBoyCleartext=true -t:Run
```

1. **Settings → Online**, add the server: `http://10.0.2.2:5280` from the Android emulator, or
   `http://<your PC's address>:5280` from a phone on the same Wi-Fi.
2. Open the same game as a desktop window, then **Pause → Online → Sign in with a name**.
3. **Channels → Pokémon Gen 1**, and challenge the desktop player (or accept their challenge).

GitHub, Discord and Google sign-in on a phone return to the app through `acidboy://auth/callback`, which only works
when the provider's callback reaches the server, so test those against a real https server.

### 3. GitHub sign-in and the admin dashboard (optional)

1. Create a GitHub OAuth app: GitHub → Settings → Developer settings → OAuth Apps → New.
   - Homepage URL: your repository or site.
   - Callback URL: `http://localhost:5280/auth/callback/github`.
2. Store its credentials and make yourself the first admin. Use your numeric GitHub id from
   `gh api user --jq .id`:

   ```sh
   cd src/server/AcidBoy.Server
   dotnet user-secrets set "Auth:Providers:github:ClientId" "<client id>"
   dotnet user-secrets set "Auth:Providers:github:ClientSecret" "<client secret>"
   dotnet user-secrets set "Admin:Bootstrap:0" "github:<your numeric id>"
   ```

3. Restart the server, open <http://localhost:5280/admin> and sign in with GitHub.

Discord and Google work the same way under `Auth:Providers:discord` and `Auth:Providers:google`;
see [Authentication](server/authentication.md).

## Where things are stored

| What | Where |
|---|---|
| Battery saves | Next to the ROM: `<rom>.sav` (second copy in a local link: `<rom>.2.sav`) |
| Save states | `states/<sha1>/` next to `settings.json` by default (`auto.state`, `1.state` to `9.state`); the first load in a session backs up the `.sav` to `.sav.bak` ([Save states](emulator/save-states.md)) |
| Emulator settings | `settings.json` in `%APPDATA%\AcidBoy`, `~/Library/Application Support/AcidBoy` or `~/.config/AcidBoy` |
| Controller mappings | `gamecontrollerdb.txt` next to `settings.json` |
| Online sign-in | In `settings.json`: DPAPI-encrypted on Windows; the file is user-only elsewhere |
| RAM dumps (Debug builds, F9) | `ram-dumps/` next to `settings.json` |
| Server data | PostgreSQL (Docker volume `acidboy-db` in development) |
| Server secrets | `dotnet user-secrets` (development) or environment variables |

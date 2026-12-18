# Troubleshooting

## Logs to look at

| Where | What it tells you |
|---|---|
| The emulator's console | `link:` lines with timestamps: link starting, linked, partner stopped answering, closed and why. Also `Loaded '...'` for each ROM and `RAM dump:` paths |
| The server's console | `Match … hosts …`, `Match … ended: <reason> by <account> (<how>), <bytes>`, bans, relay failures, hub errors (`Failed to invoke hub method …` with the reason) |
| The admin dashboard | **Matches → a match**: the timeline (who ended it, when), results and whether both emulators agreed. **Audit log**: staff actions |

## Loading games

| Symptom | Likely cause and fix |
|---|---|
| "Not a Game Boy or Game Boy Advance ROM" | Neither core recognizes the file: it has no Game Boy cartridge header (the Nintendo logo at 0x104) and no Game Boy Advance one, so it isn't a cartridge dump of either console (or it's damaged) |
| "GBA BIOS: ... is not a GBA BIOS" or "... was not found; using the built-in BIOS" | The BIOS file chosen in the settings (or with `--gba-bios`) must be exactly 16 KB. When it is gone or the wrong size, Game Boy Advance games run with the built-in BIOS. Choose the file again, or go back to the built-in BIOS |
| "Cartridge type … is not supported yet" | The game uses a mapper AcidBoy doesn't emulate yet; ROM ONLY, MBC1, MBC3 and MBC5 work (see [Emulator core](emulator/core.md)) |

## Save states

| Symptom | Likely cause and fix |
|---|---|
| Save state and Load state are grayed out | The link cable is plugged in or an online match is on. Unplug it first; linked consoles can't jump back in time on one side |
| A slot shows as empty, but its file is there | The file is damaged, or it is a state of another game (another ROM dump of it counts as another game) |
| "This state is for another game." | States load only into the ROM they were made with, the same file byte for byte |
| "This state was made by a newer version of AcidBoy." | Update AcidBoy, or use a state made by this version |
| The game lost progress after loading a state | A state brings back the battery save it was made with. The first load in a session copied the old `.sav` to `.sav.bak`: close the game and copy it back |

## Link cable

| Symptom | Likely cause and fix |
|---|---|
| "X is in the menu; waiting..." / "X paused the game" | The other player opened the menu or paused; linked games run together. The chat (**T**) doesn't pause |
| "X is not responding (Ns)" | No message from the other emulator for 4 s or more (frozen window, network problem). After 20 s the link closes on its own |
| One side shows "Linked" and the other doesn't | Check both consoles' `link:` lines and the server's `Match … ended` line; they show who unplugged and why |
| Game freezes or shows garbage in a link menu (e.g. Pokémon's "PLEASE WAIT!") | Make sure both players run the same AcidBoy version (link protocol 8; another version is refused with a message). Don't reset or reload a game while linked |
| "Online and Bluetooth GBA links need the same game on both sides" | Online and over Bluetooth, Game Boy Advance games link only as a fast link, which needs the exact same ROM on both sides (Ruby with Emerald doesn't count). Load the same game, or link over LAN/Wi-Fi, where different games link in classic mode |
| "The fast link couldn't start on one of the two devices" | One side couldn't load the other's game state, for example after a failed copy of the ROM. Check both sides run the same ROM file and the same AcidBoy version, then link again |
| "Starting fast link... N%" for several seconds | Both games' states are being sent. Over Bluetooth this takes a few seconds; the games stay frozen until it ends |
| "The two games went out of step" | A fast link checks both devices' games every second, and they differed. The link closes and each player keeps their own game. Link again; if it keeps happening, note the game and where, and report it |
| Challenge to link is grayed out on a GBA game | Your game is a Game Boy Advance game and theirs is a different game (or none). Both players need the same GBA game |
| "The other player runs an incompatible AcidBoy" | Different link protocol versions; update both |
| Direct link: "Connection refused" | The host isn't hosting, a firewall blocks port 5738, or the port isn't forwarded. Use AcidBoy Online instead to avoid port forwarding |
| Can't challenge a player | They must be in your channel or room (or be a friend), and neither of you may already be linked. Unplug first: **Online → Unplug link cable** |

## Signing in

| Symptom | Likely cause and fix |
|---|---|
| Online only offers "Add a server..." | No server is in your list yet; add one (see [Online client › Servers](emulator/online-client.md#servers)) |
| "No AcidBoy server answers at this address" | Wrong address or scheme (`http://` vs `https://`), or the server predates `/info`; `curl <server>/info` should print JSON |
| "This server is older/newer than this app" | The server and the emulator speak different AcidBoy Online versions; update the side that is behind |
| Only "Sign in with Developer" is offered | No OAuth provider or password accounts are configured on the server (`Auth:Providers:*`, `Auth:Passwords:Enabled`), or the server isn't in Development for the developer option |
| "Sign-in failed or expired. Start again from AcidBoy." | The browser step took too long or was opened twice; start again |
| GitHub says the redirect URI doesn't match | The OAuth app's callback must be exactly `<server>/auth/callback/github` |
| "This account is banned until …" | A moderator banned the account; it can sign in again when the ban ends or is lifted |
| "Your sign-in expired; please sign in again" | The refresh token expired (60 days) or was revoked |
| Phone: "Cleartext HTTP traffic … not permitted" or the server can't be added over `http://` | Phones only talk to `https` servers. For a development server, build with `-p:AcidBoyCleartext=true` (see [Getting started](getting-started.md#a-phone-optional)) |
| Phone: browser sign-in shows a 400 or "redirect" error | The server is 1.0.0 or older and accepts only the desktop's loopback redirect. Update the server, or use password sign-in |
| Phone: "Sign-in canceled" | The browser page was closed before finishing; start again from **Pause → Online** |
| Phone: no challenges arrive | Challenges reach a phone only while a game is open; the lobby shows players by the game they're playing |

## Admin dashboard

| Symptom | Likely cause and fix |
|---|---|
| "The dashboard only accepts GitHub sign-in." | Sign in from the dashboard's own **Sign in with GitHub** button; other providers don't open the dashboard |
| "GitHub sign-in is not configured" | Set `Auth:Providers:github:ClientId` and `ClientSecret` and restart |
| Access denied after signing in | The account isn't staff. Add its GitHub identity to `Admin:Bootstrap`, or have an Admin grant a role |
| "The connection to the dashboard was lost" | The server restarted or the network dropped; reload the page |
| Unstyled pages | The CSS wasn't generated: build without `AcidBoySkipTailwind`, with network access, once per Tailwind version |

## Server

| Symptom | Likely cause and fix |
|---|---|
| Won't start: "Auth:SigningKey must be …" | Set a base64 key of 32+ bytes |
| Can't connect to the database | Start PostgreSQL (`dotnet run --project src/server/AcidBoy.AppHost`, or `docker compose -f src/server/docker-compose.yml up -d`) and check `ConnectionStrings:AcidBoy` |
| Aspire AppHost: `postgres` never starts | Start Docker. If you deleted the AppHost's user secrets, the new password no longer matches the kept volume: remove the `acidboy-aspire-db` volume and the `postgres-*` container |
| Port 5280 (or 5000) already in use | Another app uses it; change `applicationUrl` in `Properties/launchSettings.json` or `--urls` |
| `dotnet build` can't copy files: "used by another process" | The server is running from that build; stop it first |
| "Failed executing DbCommand" once on a new database | EF probing for its migrations table; harmless |

## Results and leaderboards

| Symptom | Likely cause and fix |
|---|---|
| A match has no winner | Only games with a tracker report results ([Win detection](emulator/win-detection.md)); a result also needs **both** emulators to report the same thing |
| "One side only" / "Reports differ" on a result | One emulator missed it (e.g. it joined late) or saw something else; such results never count |
| A leaderboard doesn't show a new result | It updates as soon as the match is decided. A match without a set result is decided when it ends |

# AcidBoy Online in the emulator

Main menu → **Online...** connects to an AcidBoy server. The mobile app has the same online play from its pause menu
([Mobile app › AcidBoy Online](mobile-app.md#acidboy-online)). Anyone can run one
([Running your own server](../server/self-hosting.md)), so there is no built-in server: the first time,
Online asks for one. Everything here uses the server's [REST API](../server/api.md), its
[lobby hub](../server/lobby-hub.md) and its [link relay](../server/relay.md).

## Servers

**Online > Servers...** lists the servers you added, each with its own sign-in.

- **Add a server...** asks for the address (`acidboy.example.com`, `https://play.example.org`,
  `192.168.1.20:8080`). Without a scheme, a domain gets `https://`; localhost, IP addresses and `.local`
  names get `http://`. The emulator asks the server's `/info` first and adds it only if it is an
  AcidBoy server speaking the same online version (`OnlineProtocol.Version`); otherwise it says which
  side needs updating. Then it shows the server's name and message of the day.
- **Selecting a server** offers *Use this server*, *Sign out* (forgets its sign-in) and *Remove*.
  Switching keeps every server's sign-in, so switching back signs in again without asking.
- **The Online menu** shows the server's name in its status line and its message of the day at the top.
- **`--server url`** picks a server for one run. If it is in the list, that server's sign-in is used and
  kept up to date; otherwise nothing is saved, and Servers... is disabled.

Settings from before the server list carry over: the old server and its sign-in become the first entry
(the old `localhost` default only if you had signed in to it).

## Signing in

| Option | How it works |
|---|---|
| GitHub, Discord, Google | AcidBoy opens your browser at the server's sign-in page, waits on a loopback port, and receives a one-time code (OAuth with PKCE, see [Authentication](../server/authentication.md)). On a phone, the system's sign-in sheet opens instead and returns to the app through `acidboy://auth/callback` |
| Username and password | Servers with password accounts: *Sign in*, or *Create an account* where the server allows it. The password is entered twice for a new account and shown as `*` |
| Developer | Development servers only: just a name, no password |

- **Staying signed in:** each server's sign-in is remembered as a refresh token in `settings.json`, encrypted with DPAPI
  on Windows and in a user-only file elsewhere, until you choose **Sign out**.
- **Unencrypted servers:** before you type a password for a plain `http://` server outside the local network,
  the emulator warns that it would travel unencrypted.
- **Browser sign-in on a Steam Deck:** do it once from Desktop Mode; Gaming Mode then stays signed in.
- **Banned accounts:** sign-in is refused with the reason and the end date.

<img src="../../public/screenshots/online-sign-in.png" alt="Online menu before signing in: GitHub and Developer sign-in, and the server" width="400">

## The Online menu

| Item | What it does |
|---|---|
| Unplug link cable | Shown while linked; ends the link (the other player is told) |
| Challenge from X... | An open challenge (also answerable with **Y**/**N** from the pop-up) |
| Back to *lobby*... | The channel or room you are in |
| Channels... | Public lobbies with player counts (General, Pokémon Gen 1/2/3, Tetris, plus any an admin creates) |
| Private room... | Create a room (optionally with a password) and share its 6-character invite code, or join one |
| Friends... | Requests to accept or decline, friends with their status, find players by name |
| Match history... | Every match with a W/L/D badge and the score |
| My records... | Your wins, losses and draws per game |
| Leaderboards... | The top players per game, ranked by verified match wins |
| Change password... | Servers with password accounts |
| Servers... | Switch servers or add one (see [Servers](#servers)) |
| Sign out | |

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-menu.png" alt="Online menu after signing in" width="400"><br><sub>Online menu</sub></td>
    <td align="center"><img src="../../public/screenshots/online-channels.png" alt="Channel list with player counts" width="400"><br><sub>Channels</sub></td>
  </tr>
</table>

### Lobby screen

- **Players:** the screen lists the players in your channel or room with their loaded game and status (Linked).
- **Player actions:** pick a player to **Challenge to link**, **Add friend**, **Invite to my room** (friends) or remove them.
- **Restriction while linked:** you can't challenge while you are linked; unplug first.
- **Game Boy Advance games:** with a GBA game loaded, you can challenge only players who show the same game (the
  same ROM, by its SHA-1). For anyone else, **Challenge to link** is off, and the reason shows under the player's name.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-lobby.png" alt="Lobby screen for the General channel: chat, two players and their games" width="400"><br><sub>Desktop</sub></td>
    <td align="center"><img src="../../public/screenshots/mobile-online-lobby.png" alt="The phone app's General channel: three players, each with their game and a Challenge button" width="206"><br><sub>Phone</sub></td>
  </tr>
</table>

### Challenges

1. The challenged player gets a pop-up: "X (POKEMON RED) wants to link with you", **Y** accepts and **N** declines.
2. It expires after 30 seconds.
3. On accept, both emulators plug their cable into the server's relay and the link starts. Online links always use the Internet sync setting.
4. With a GBA game loaded, a challenge from a player with another game (or none) is declined at once. A pop-up gives
   the reason: "Game Boy Advance games link online only with the same game".

### Game Boy Advance matches

An online GBA match is always a fast (mirrored) link, whatever the **Network link** setting says:
- **Same game:** both players need the exact same ROM. If the games differ, or the other side can't load your
  game's state, the link closes and says why.
- **Start:** each side sends its console's state through the relay. The link status shows the progress.
- **Input delay:** both sides then run both games, and only button presses travel. The delay (1 to 12 frames) comes
  from the slowest of ten round trips. The corner indicator shows "Fast link, input delay N frames".
- **Loading a game** during the match unplugs the cable.
- **Results:** Pokémon Emerald (English) reports link battles and trades like the Game Boy Pokémon games
  ([Win detection](win-detection.md)). Other GBA matches appear in the match history with no rounds, score or
  leaderboard entries.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-lobby-gba.png" alt="The General channel with a GBA game loaded: Alex (you) and Robin play GBA Tests, Sam plays ARM Tests" width="400"><br><sub>A lobby with GBA games</sub></td>
    <td align="center"><img src="../../public/screenshots/online-player-gba.png" alt="Sam's player screen: Challenge to link is grayed out, and under the name: Can't challenge: Game Boy Advance games link online only with the same game" width="400"><br><sub>Another game: no challenge</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-linked-gba.png" alt="A GBA test ROM linked online, with 'Linked: Robin (Fast link, input delay 2 frames)' in the bottom-right corner" width="400"><br><sub>A fast link through the relay</sub></td>
    <td align="center"><img src="../../public/screenshots/online-declined-gba.png" alt="A pop-up: Declined Jo's challenge (GBA Tests): Game Boy Advance games link online only with the same game" width="400"><br><sub>A challenge with another game, declined</sub></td>
  </tr>
</table>

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-challenge.png" alt="Challenge pop-up in the top-right corner: Y accepts, N declines" width="400"><br><sub>An incoming challenge</sub></td>
    <td align="center"><img src="../../public/screenshots/online-linked.png" alt="Linked game with the 'Linked: Misty' indicator" width="400"><br><sub>Linked through the relay</sub></td>
  </tr>
</table>

### Chat

Press **T** to open the chat over the running game:
- **The game keeps running** while you type, with its buttons released.
- **Keys:** **Enter** sends and keeps the line open. Enter on an empty line, or **Esc**, returns to the game. **PgUp/PgDn**, the mouse wheel and **End** scroll.
- **Notices:** joins and leaves appear as dimmed lines.
- **While the chat is closed:** new messages show briefly in the bottom-left corner with an unread count.
- **Limits:** messages are up to 200 characters, 5 messages per 5 seconds. Muted players are told until when.

<img src="../../public/screenshots/online-chat.png" alt="Chat overlay over the running game" width="400">

### Notifications

Pop-ups in the top-right corner show server and moderator messages:
- friend requests and friends coming online;
- kicks, mutes and bans;
- a closed channel;
- the end of a set: "You won the set 5-3 (Tetris)".

Challenges and invites stay until answered with **Y**/**N** or until they expire.

## Match history

Each match shows the opponent, the game, the score and a badge:
- **[W]** won;
- **[L]** lost;
- **[D]** draw.

Opening one shows:
- both games, when it started and how long it lasted;
- how it ended and who ended it;
- every round, battle and trade, marked **Verified** (both emulators saw it) or **One side only** (it doesn't count).

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/match-history.png" alt="Match history list" width="400"><br><sub>Match history</sub></td>
    <td align="center"><img src="../../public/screenshots/match-detail.png" alt="One match: both games, start, length and how it ended" width="400"><br><sub>A match</sub></td>
  </tr>
</table>

See [Win detection](win-detection.md) for which games report results and [Data model](../server/data-model.md#match-outcomes)
for how a winner is decided.

## Code map

The platform-free part is shared with the mobile app in `src/AcidBoy.Online.Client` (namespaces `AcidBoy.Online`
and `AcidBoy.Online.Games`); the desktop's own part is in `src/AcidBoy.Desktop/Online/`.

| Type | Role |
|---|---|
| `OnlineClient` (shared) | Sign-in, token refresh, REST calls, the SignalR hub connection; mirrors the lobby for the menus. Used from the main thread only; background work posts results through `Poll()`. `Version` counts changes for `LiveMenuScreen`s. `Probe` and every sign-in check `/info` (`CompatibilityProblem`); `SetServer` switches servers without revoking the old sign-in; `RefreshTokenChanged` says which server a token belongs to |
| `IOAuthBrowser`, `OAuthRequest` (shared) | How a browser sign-in returns its code; the PKCE verifier, challenge, state and start URL |
| `OAuthLoopback` | The desktop's `IOAuthBrowser`: loopback TCP listener, state check |
| `SecretProtector` | DPAPI protection of the saved refresh token |
| `OnlineMenus` | All Online screens |
| `ChatOverlay` | The chat panel, unread badge and peek feed |
| `MatchResults` (shared) | Describes results from the player's side ("Round 3: you won (2-1), Pikachu vs Squirtle") |
| `Games/` (shared) | [Result trackers](win-detection.md); `RamDump` stays in the desktop |

`DesktopApp` connects the pieces:
- `StartOnlineMatch` builds a `NetworkLink` over `OnlineClient.OpenRelayAsync` when the server sends `MatchReady`;
- `TrackGameResults` reports what the tracker sees;
- `OpenChat` opens the chat overlay.

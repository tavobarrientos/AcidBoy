# Lobby hub (SignalR)

The real-time lobby is a SignalR hub at **`/hubs/lobby`**. Connect with an access token: the
`access_token` query parameter, or the client library's `AccessTokenProvider`. Method names are
constants in `AcidBoy.Online.Contracts` (`LobbyServer`, `LobbyClient`).

## Concepts

- **Lobbies** are either public **channels** (`channel:<id>`, stored in the database, managed by
  admins) or private **rooms** (`room:<CODE>`, created by players, 6-character invite code from
  `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, optional password, at most 8 players, gone when empty).
- **One lobby at a time:** a player is in at most one lobby. Joining another leaves the current one.
- **Presence** is `Online` or `InMatch`, and friends are told when it changes.
- **Live state is in memory** (`LobbyState`, one lock; messages are sent after releasing it).

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-lobby.png" alt="A channel in the emulator: the players in it and the games they have loaded" width="400"><br><sub>A channel, as the emulator shows it</sub></td>
    <td align="center"><img src="../../public/screenshots/online-chat.png" alt="Lobby chat open over a running game" width="400"><br><sub>Lobby chat over the game</sub></td>
  </tr>
</table>

## Client → server

| Method | Arguments → result | Notes |
|---|---|---|
| `SetGame` | `GameInfo?` (`title`, `sha1`) | The loaded game, shown to others |
| `ListChannels` | → `[ChannelDto]` | With member counts |
| `JoinChannel` | `channelId` → `LobbyDto` | |
| `CreateRoom` | `password?` → `LobbyDto` | You become the owner |
| `JoinRoom` | `inviteCode, password?` → `LobbyDto` | Fails: no such code, room full, wrong password |
| `LeaveLobby` | | |
| `SendChat` | `text` | Up to 200 characters, control characters removed, 5 messages per 5 s; refused while muted |
| `Challenge` | `accountId` → `challengeId` | The target must be in your lobby or be a friend; neither of you may be linked; one open challenge per pair |
| `RespondToChallenge` | `challengeId, accept` | Only the challenged player |
| `CancelChallenge` | `challengeId` | Only the challenger |
| `InviteToRoom` | `friendId` | You must be in a room; the friend must be online |

`LobbyDto` is the lobby you joined:
- `target` and `name`;
- `inviteCode`, `ownerId` and `hasPassword` (for rooms);
- `members`, each a `MemberDto`: account, game, status;
- `recentChat`.

Refusals are `HubException`s whose message is meant for the player.

## Server → client

| Method | Arguments | When |
|---|---|---|
| `EnteringLobby` | `target` | You are joining that lobby: its events follow (see below) |
| `LobbyEntered` | `LobbyDto` | The lobby you joined, the same as the join's reply, in order with its events (see below) |
| `MemberJoined` / `MemberLeft` / `MemberUpdated` | `MemberDto` / `accountId` / `MemberDto` | Changes in your lobby (game loaded, linked) |
| `Chat` | `ChatMessageDto` | A message in your lobby |
| `ChallengeReceived` | `ChallengeDto` | Someone challenged you |
| `ChallengeClosed` | `challengeId, reason` | Declined, canceled, expired (30 s) or a player went offline |
| `MatchReady` | `MatchReadyDto` (`matchId`, `relayTicket`, `isHost`, `opponent`) | A challenge was accepted: connect to the relay now |
| `PresenceChanged` | `PresenceDto` | A friend came online, went offline, or started or finished a link |
| `FriendUpdated` | `FriendDto` | A friend request arrived or a friendship changed |
| `RoomInvite` | `RoomInviteDto` | A friend invited you to their room |
| `Notice` | `string` | A server or moderator message: kicked, muted, banned, channel closed |

**Joining at the same moment as someone else.** The server adds your connections to the lobby's group before it
takes the member list for the reply, so a player who joins or leaves at the same time is in the list, in an event,
or both. The .NET SignalR client handles a reply apart from the events, so the reply can overtake events sent before
it; `LobbyEntered` carries the same lobby in order with them. A client keeps the member events it gets between
`EnteringLobby` and `LobbyEntered`, then applies them in order on top of `LobbyEntered`'s list (`OnlineClient` does,
and shows the reply only when it comes first or the server sends no `LobbyEntered`). Events before `EnteringLobby`
belong to the lobby you left. Clients that don't handle the two events ignore them.

## A challenge, end to end

```mermaid
sequenceDiagram
    participant A as Player A
    participant H as Lobby hub
    participant B as Player B
    participant R as Relay
    A->>H: Challenge(B)
    H->>B: ChallengeReceived
    B->>H: RespondToChallenge(id, true)
    H->>H: create Match (A host, B guest), two relay tickets
    H->>A: MatchReady(ticket A, isHost)
    H->>B: MatchReady(ticket B)
    A->>R: /relay/{match}?ticket=A
    B->>R: /relay/{match}?ticket=B
    R-->>A: link cable bytes
    R-->>B: link cable bytes
```

Both players are marked `InMatch` until the relay session ends. If neither reaches the relay, the
match ends as `NeverConnected` after twice the relay's wait time.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/online-challenge.png" alt="A challenge pop-up over the game: Y to accept, N to decline" width="400"><br><sub><code>ChallengeReceived</code>: the pop-up player B sees</sub></td>
    <td align="center"><img src="../../public/screenshots/online-linked.png" alt="The game running with the linked indicator in the corner" width="400"><br><sub>After <code>MatchReady</code>: linked through the relay</sub></td>
  </tr>
</table>

## Connection lifecycle

- A player is online while they have at least one hub connection.
- When the last one closes, the player leaves their lobby, their open challenges close, and friends see them go offline.
- The emulator reconnects automatically and rejoins its channel or room.

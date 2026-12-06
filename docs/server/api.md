# REST API

JSON over HTTP. Field names are camelCase, and the types live in `AcidBoy.Online.Contracts`
(`Dtos.cs`). Endpoints marked 🔒 need `Authorization: Bearer <access token>`; without one they
answer 401, and for a banned account 401 as well. The `/auth/password` endpoints are rate limited per
IP address (`Auth:Passwords:RequestsPerMinute`, 429 beyond it).

## Authentication

| Method and path | Body | Answer |
|---|---|---|
| `GET /auth/providers` | — | `[ProviderDto]` (`id`, `name`) of the enabled sign-ins, including `dev` when enabled |
| `GET /auth/{provider}/start?redirect_uri&code_challenge&state` | — | Redirect to the provider. 400 if the redirect isn't loopback or the challenge is missing; 404 for a disabled provider |
| `GET /auth/callback/{provider}` | — | Used by the provider |
| `GET /auth/complete` | — | Redirect to the loopback URI with `code` and `state` |
| `POST /auth/token` | `TokenRequest` (`code`, `codeVerifier`) | `TokenResponse`; 401 bad code or verifier; 403 banned |
| `POST /auth/dev` | `DevLoginRequest` (`name`) | `TokenResponse`; 404 when disabled; 403 banned |
| `POST /auth/password/register` | `PasswordSignInRequest` (`userName`, `password`) | `TokenResponse`; 400 invalid name or password; 403 registration closed; 409 name taken; 404 when passwords are off |
| `POST /auth/password/login` | `PasswordSignInRequest` | `TokenResponse`; 401 wrong username or password; 429 locked after repeated failures; 403 banned; 404 when off |
| `POST /auth/password/change` 🔒 | `PasswordChangeRequest` (`currentPassword`, `newPassword`) | 204; 400 with the reason; 404 when off |
| `POST /auth/refresh` | `RefreshRequest` (`refreshToken`) | `TokenResponse` with a new refresh token; 401 invalid or expired; 403 banned |
| `POST /auth/logout` | `RefreshRequest` | 204 |
| 🔒 `GET /me` | — | `AccountDto` (`id`, `displayName`, `avatarUrl`) |

`TokenResponse`: `accessToken`, `accessTokenExpires`, `refreshToken`, `account`. Refusals with a
reason use `ErrorResponse` (`error`).

## Matches and results

The emulator's match history and match pages are drawn from `GET /me/matches` and `GET /me/matches/{id}`:

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/match-history.png" alt="Match history in the emulator" width="400"><br><sub><code>GET /me/matches</code></sub></td>
    <td align="center"><img src="../../public/screenshots/match-detail.png" alt="A match in the emulator, with its rounds" width="400"><br><sub><code>GET /me/matches/{id}</code></sub></td>
  </tr>
</table>

| Method and path | Body | Answer |
|---|---|---|
| 🔒 `GET /me/matches?page=0` | — | `[MatchSummaryDto]`, 20 per page, newest first |
| 🔒 `GET /me/matches/{id}` | — | `MatchDetailDto`; 404 unless you played in it |
| 🔒 `POST /matches/{id}/results` | `ReportResultRequest` (`sequence`, `kind`, `payload`) | 204; 400 invalid (payload must be a JSON object ≤ 4 KB); 403 not a player; 404; 409 already reported, or both created the row at once (retry) |
| 🔒 `GET /me/records` | — | `[PlayerRecordDto]`: wins, losses, draws, rounds per game |
| 🔒 `GET /leaderboards` | — | `[LeaderboardGameDto]` (`gameKey`, `gameName`, `players`) |
| 🔒 `GET /leaderboards/{gameKey}?top=50` | — | `LeaderboardDto` with up to 100 ranked `entries` |

**`MatchSummaryDto`**, from the viewer's side:

| Field | Meaning |
|---|---|
| `matchId` | |
| `opponent` | |
| `wasHost` | Whether you were the host |
| `gameTitle`, `opponentGameTitle` | |
| `startedAt`, `endedAt`, `endReason` | `Clean`, `Disconnect`, `Timeout`, `NeverConnected`, `Error`, `Moderated` |
| `results` | Each with `sequence`, `kind`, `payload`, `verified` |
| `gameKey` | |
| `outcome` | `Undecided`, `Won`, `Lost`, `Draw` |
| `wins`, `losses`, `draws` | Verified rounds |

**`MatchDetailDto`** adds:
- `host` and `guest`;
- both ROM SHA-1s;
- `connectedAt`;
- `endedBy`;
- `bytesRelayed`.

Result kinds and payloads are described in [Win detection](../emulator/win-detection.md#what-gets-reported);
how they decide a match in [Data model](data-model.md#match-outcomes).

## Friends and players

| Method and path | Answer |
|---|---|
| 🔒 `GET /me/friends` | `[FriendDto]`: `account`, `status` (`Pending`/`Accepted`), `incoming`, `presence` (`Offline`/`Online`/`InMatch`) |
| 🔒 `POST /me/friends/{accountId}` | Sends a request, or accepts theirs: `"Requested"`, `"Accepted"` or `"AlreadyFriends"`; 404; 400 for yourself or over 200 friends and requests |
| 🔒 `DELETE /me/friends/{accountId}` | Removes a friend, declines or withdraws a request; 204 or 404 |
| 🔒 `GET /accounts?name=` | Up to 20 accounts whose name contains the text (at least 2 characters) |

Friend changes are also pushed through the [lobby hub](lobby-hub.md) (`FriendUpdated`, `PresenceChanged`).

## Other

| Path | |
|---|---|
| `GET /` | `AcidBoy server` |
| `GET /info` | `ServerInfoDto`: `name`, `motd`, `serverVersion`, `protocolVersion` (`OnlineProtocol.Version`), `passwordSignIn`, `passwordRegistration`. The emulator asks this before adding a server and before signing in, and refuses a different protocol version |
| `GET /health` | `Healthy` or `Unhealthy` (the server and its database), for monitoring and load balancers |
| `GET /alive` | `Healthy` while the process runs, without checking the database |
| `/hubs/lobby` | [Lobby hub](lobby-hub.md) |
| `/relay/{matchId}?ticket=` | [Link relay](relay.md) |
| `/admin/...` | [Admin dashboard](../admin/dashboard.md) |

# Game server overview (`AcidBoy.Server`)

An ASP.NET Core (.NET 10) application with PostgreSQL. It serves four things from one process:

| Part | Path | Technology | Docs |
|---|---|---|---|
| REST API | `/auth/*`, `/me/*`, `/matches/*`, `/leaderboards/*`, `/accounts` | Minimal APIs, JWT bearer | [REST API](api.md) |
| Lobby | `/hubs/lobby` | SignalR | [Lobby hub](lobby-hub.md) |
| Link relay | `/relay/{matchId}` | WebSockets | [Link relay](relay.md) |
| Admin dashboard | `/admin` | Blazor Server, Tailwind CSS v4, cookie auth | [Admin dashboard](../admin/dashboard.md) |

<img src="../../public/screenshots/admin-overview.png" alt="Admin dashboard overview: players online, accounts, matches per day, how matches ended and the most played games" width="720">

```mermaid
flowchart TB
    subgraph Server["AcidBoy.Server"]
        direction TB
        Auth["Auth/<br/>TokenService · OAuthSetup · AccountService<br/>ModerationCache · LoginCodes"]
        Lobby["Lobby/<br/>LobbyHub · LobbyState (in memory)<br/>FriendService · PresenceNotifier"]
        Relay["Relay/<br/>LinkRelay · RelayTickets"]
        Matches["Matches/<br/>MatchService · LeaderboardService"]
        Admin["Admin/<br/>AdminSetup · AdminService · Blazor pages"]
        Data["Data/<br/>AcidBoyDb (EF Core) · Migrations"]
    end
    Lobby --> Matches
    Relay --> Matches
    Relay --> Lobby
    Admin --> Lobby & Relay & Matches & Auth
    Auth & Lobby & Matches & Admin --> Data
    Data --> PG[(PostgreSQL)]
```

## What is stored where

| In PostgreSQL (survives restarts) | In memory (lost on restart) |
|---|---|
| Accounts, linked sign-ins, roles, bans, mutes | Who is online and which lobby they are in |
| Refresh tokens (hashed) | Private rooms |
| Channels | Recent chat (last 50 messages per lobby) |
| Friendships | Open challenges |
| Matches, results, player records | Relay sessions in progress |
| Audit log | One-time sign-in codes, used relay tickets |

Because the live lobby is in memory, **run a single server instance**. On startup the server:
1. applies migrations;
2. closes matches a previous run left open;
3. decides finished matches that have results but no outcome yet;
4. promotes bootstrap admins.

## Configuration

Settings come from `appsettings.json`, `appsettings.{Environment}.json`, user-secrets (in
Development) and environment variables (`Auth__SigningKey` and so on).

| Setting | Default | Meaning |
|---|---|---|
| `ConnectionStrings:AcidBoy` | dev: `Host=localhost;Port=5432;Database=acidboy;Username=acidboy;Password=acidboy` | PostgreSQL connection |
| `Database:MigrateOnStartup` | `true` | Apply EF Core migrations at startup |
| `Auth:SigningKey` | dev key in `appsettings.Development.json` | Base64, 32+ bytes. Signs access tokens and relay tickets. **Required**: the server refuses to start without it |
| `Auth:Issuer` | `acidboy` | JWT issuer and audience |
| `Auth:AccessTokenLifetime` | `00:15:00` | |
| `Auth:RefreshTokenLifetime` | `60.00:00:00` | |
| `Auth:EnableDevLogin` | `true` in Development | Name-only sign-in. **Never enable on a public server** |
| `Auth:Passwords:Enabled` | `false` | Username and password accounts; see [Authentication](authentication.md#username-and-password) |
| `Auth:Passwords:Registration` | `Open` | `Open` (players create accounts) or `Closed` (staff do, in the dashboard) |
| `Auth:Passwords:MaxFailedAttempts`, `LockoutDuration`, `RequestsPerMinute` | `5`, `00:05:00`, `10` | Lockout after wrong passwords, and the per-IP rate limit |
| `Auth:Providers:{github,discord,google}:ClientId/ClientSecret` | empty | OAuth apps; a provider without both is hidden |
| `Admin:Bootstrap` | empty | Identities that are always Admins, e.g. `["github:580551", "local:owner"]` |
| `Server:Name` | the host name | How the server introduces itself in the emulator (`/info`) |
| `Server:Motd` | empty | Message of the day, shown in the emulator's Online menu |
| `ReverseProxy:KnownProxies`, `KnownNetworks` | empty | Proxies (addresses, or networks in CIDR) whose `X-Forwarded-For`/`-Proto` are trusted, besides this machine |
| `ReverseProxy:TrustAll` | `false` | Trust forwarded headers from anyone; only when nothing but the proxy can reach the server (the Docker setup) |
| `DataProtection:KeysPath` | empty (in memory) | Folder for the keys behind the admin cookie and OAuth state, so they survive restarts. `/data/keys` in the Docker image |
| `Relay:WaitForPartner` | `00:00:30` | How long the first player waits for the second at the relay |
| `Relay:IdleTimeout` | `00:10:00` | A relayed match with no traffic for this long ends |

Generate a signing key with `openssl rand -base64 32` (or any 32 random bytes in base64). Keep
secrets in user-secrets or environment variables, never in `appsettings.json`.

## Running

With [.NET Aspire](https://aspire.dev), one command runs everything (needs Docker):

```sh
dotnet run --project src/server/AcidBoy.AppHost          # dashboard on http://localhost:15280
```

| Resource | What it is |
|---|---|
| `postgres` | PostgreSQL 17 container, volume `acidboy-aspire-db`, kept between runs (persistent lifetime) |
| `acidboy` | The database; passed to the server as `ConnectionStrings:AcidBoy` |
| `server` | `AcidBoy.Server` on http://localhost:5280 (its launch profile), started once the database is up. Links to the server and `/admin` |

<img src="../../public/screenshots/aspire-dashboard.png" alt="Aspire dashboard: the postgres container, the acidboy database and the server, all running, with links to the server and the admin dashboard" width="720">

The PostgreSQL password is generated on the first run and kept in the AppHost's user secrets
(`dotnet user-secrets list --project src/server/AcidBoy.AppHost`). The server's other settings come
from its own `appsettings.Development.json` and user secrets, as without Aspire.

`AcidBoy.ServiceDefaults` adds OpenTelemetry (ASP.NET Core, HttpClient, runtime and EF Core/Npgsql)
and service discovery to the server. Telemetry is exported only when `OTEL_EXPORTER_OTLP_ENDPOINT`
is set, which the AppHost does. The AppHost watches the server's own `/health`.

Without Aspire:

```sh
docker compose -f src/server/docker-compose.yml up -d    # PostgreSQL 17, volume acidboy-db
dotnet run --project src/server/AcidBoy.Server           # http://localhost:5280 (launchSettings)
```

The two setups use different volumes, so their data is separate.

## Deploying

[Running your own server](self-hosting.md) is the step-by-step guide: the Docker image with
PostgreSQL and Caddy (`deploy/docker`), or the release archives with systemd (`deploy/systemd`).
`.github/workflows/server.yml` publishes the image to `ghcr.io/tavobarrientos/acidboy-server` (`edge` from
`main`), and the release workflow calls it to add the versioned image and the archives to each release. In short:

1. **Put it behind HTTPS.** A reverse proxy (Caddy, nginx, a cloud load balancer) is fine:
   - `X-Forwarded-For` and `X-Forwarded-Proto` are honored from this machine, or from the proxies in
     `ReverseProxy`;
   - the proxy must pass WebSockets through for `/hubs/lobby`, `/relay/*` and `/admin/_blazor`;
   - use a whole (sub)domain: the server can't run under a path.
2. **Set production configuration:**
   - `ASPNETCORE_ENVIRONMENT=Production` (the default outside `dotnet run`);
   - a real `Auth:SigningKey`;
   - the connection string;
   - a sign-in: `Auth:Passwords:Enabled`, or OAuth credentials whose callbacks point at
     `https://<host>/auth/callback/<provider>`;
   - `Admin:Bootstrap`;
   - `DataProtection:KeysPath`.
3. **Leave `Auth:EnableDevLogin` off**, which is its default outside Development. The server logs a
   warning if it is on.
4. **Run one instance**; see above.
5. **Monitor** `/health` (server and database) or `/alive` (process only).
6. **Building the server** needs network access once per Tailwind version, to download the CLI (or
   build with `-p:AcidBoySkipTailwind=true` and ship a previously generated `wwwroot/admin.css`).

WebSocket keep-alives ping every 10 s and drop a peer that hasn't answered for 20 s more, so a
crashed or unplugged PC is noticed within about half a minute.

## Logging

The server logs at Information level:
- matches starting and ending, with the reason, who ended it and the bytes relayed;
- bans;
- relay failures.

EF Core's command log is at Warning. The "Failed executing DbCommand" line on a brand-new database is
EF probing for its migrations table, and is harmless.

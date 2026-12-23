# Running your own server

Anyone can run an AcidBoy Online server: for friends, a community or a single household. Players add
its address in the emulator under **Online > Servers > Add a server**. Each server keeps its own
accounts, friends, match history and leaderboards.

There are two ways to run it:
- **Docker** (recommended): the server, PostgreSQL and Caddy, which gets HTTPS certificates by itself.
- **Without Docker:** a release archive, your own PostgreSQL, systemd and a reverse proxy.

## What you need

- A machine reachable from the internet: a small VPS (1 CPU, 1 GB RAM is plenty) or a computer at home
  with ports 80 and 443 forwarded to it.
- A domain or subdomain whose DNS `A`/`AAAA` record points at that machine, e.g. `acidboy.example.com`.
  Use a whole (sub)domain: the server can't run under a path like `example.com/acidboy`.
- For the Docker setup, Docker with the Compose plugin.

For a LAN party you can skip the domain: run it on a PC in the network and add `http://<its IP>:8080`
(see [Testing on your own computer](#testing-on-your-own-computer)).

## With Docker

The files are in [`deploy/docker`](https://github.com/tavobarrientos/AcidBoy/tree/main/deploy/docker):
`docker-compose.yml`, `Caddyfile` and `.env.example`.

```sh
mkdir acidboy && cd acidboy
for f in docker-compose.yml Caddyfile .env.example; do
  curl -fsSLO "https://raw.githubusercontent.com/tavobarrientos/AcidBoy/main/deploy/docker/$f"
done
cp .env.example .env
openssl rand -base64 24   # paste as POSTGRES_PASSWORD
openssl rand -base64 32   # paste as ACIDBOY_SIGNING_KEY
nano .env                 # set ACIDBOY_DOMAIN and the rest
docker compose up -d
```

After a minute, `https://<your domain>/info` answers with the server's name and version, and
`https://<your domain>/health` with `Healthy`.

### Settings (`.env`)

| Setting | Meaning |
|---|---|
| `ACIDBOY_DOMAIN` | The domain players type. Caddy gets its certificate |
| `POSTGRES_PASSWORD` | The database password; only the server uses it |
| `ACIDBOY_SIGNING_KEY` | Signs sign-ins and relay tickets. Keep it: changing it signs everyone out |
| `ACIDBOY_NAME`, `ACIDBOY_MOTD` | The name players see in their server list, and a message of the day in the Online menu |
| `ACIDBOY_PASSWORDS` | `true` (default): username and password accounts |
| `ACIDBOY_REGISTRATION` | `Open`: anyone can create an account in the emulator. `Closed`: staff create accounts in the admin dashboard |
| `ADMIN_BOOTSTRAP` | Who becomes Admin; see [Becoming admin](#becoming-admin) |
| `GITHUB_*`, `DISCORD_*`, `GOOGLE_*` | Optional OAuth sign-in; see [Sign-in with GitHub, Discord or Google](#sign-in-with-github-discord-or-google) |
| `ACIDBOY_VERSION` | The image tag: `latest`, a version such as `1.2.0`, or `edge` (the main branch) |

Any other server setting from [Configuration](overview.md#configuration) can be added to the
`environment` of the `server` service, with `__` between sections (`Relay__IdleTimeout: "00:20:00"`).

### Updating

```sh
docker compose pull && docker compose up -d
```

The server applies database migrations when it starts. Pin `ACIDBOY_VERSION` to a version to update
only when you choose to. [Back up the database](#backups) first.

**The Pokémon Gen 3 channel** (`pokemon-gen3`) comes with a migration. It goes after Pokémon Gen 2, or last if
you deleted that one, and your other channels keep their order. If you already made a channel with that id,
nothing changes.
- With `Database:MigrateOnStartup` off, apply it from a checkout of the same version:
  ```sh
  dotnet tool restore
  dotnet ef database update --project src/server/AcidBoy.Server --connection "Host=...;Database=acidboy;Username=acidboy;Password=..."
  ```
- Rolling the migration back removes the channel only if the channels are exactly the built-in five in their
  original order. Check them first: a channel you made yourself with the same name, description and place looks
  the same as the built-in one, and is removed too.

## Without Docker

1. **Download** `acidboy-server-<version>-linux-x64.tar.gz` (or `linux-arm64`, or `win-x64.zip`) from the
   [releases](https://github.com/tavobarrientos/AcidBoy/releases). The archives are self-contained: no
   .NET install is needed.
2. **Create the database** in PostgreSQL 14 or newer:
   ```sh
   sudo -u postgres psql -c "CREATE USER acidboy PASSWORD 'change-me';" -c "CREATE DATABASE acidboy OWNER acidboy;"
   ```
3. **Install** the server and its service (`acidboy-server.service` and `server.env.example` are in the archive):
   ```sh
   sudo useradd --system --home /opt/acidboy-server --shell /usr/sbin/nologin acidboy
   sudo mkdir -p /opt/acidboy-server
   sudo tar -xzf acidboy-server-<version>-linux-x64.tar.gz -C /opt/acidboy-server
   sudo install -D -m 600 /opt/acidboy-server/server.env.example /etc/acidboy/server.env
   sudo nano /etc/acidboy/server.env       # connection string, signing key, ...
   sudo cp /opt/acidboy-server/acidboy-server.service /etc/systemd/system/
   sudo systemctl enable --now acidboy-server
   ```
   The server listens on `127.0.0.1:5280` and keeps its Data Protection keys in `/var/lib/acidboy-server`.
4. **Put a reverse proxy with HTTPS in front.** It must pass WebSockets through (`/hubs/lobby`,
   `/relay/*`, `/admin/_blazor`). A proxy on the same machine is trusted for `X-Forwarded-*`; for one
   elsewhere, set `ReverseProxy__KnownProxies__0` (or `KnownNetworks`, in CIDR).

   Caddy (`/etc/caddy/Caddyfile`):
   ```
   acidboy.example.com {
       reverse_proxy 127.0.0.1:5280
   }
   ```
   nginx:
   ```nginx
   server {
       listen 443 ssl;
       server_name acidboy.example.com;
       # ssl_certificate ... (e.g. from certbot)
       location / {
           proxy_pass http://127.0.0.1:5280;
           proxy_http_version 1.1;
           proxy_set_header Upgrade $http_upgrade;
           proxy_set_header Connection $connection_upgrade;  # map $http_upgrade $connection_upgrade { default upgrade; '' close; }
           proxy_set_header Host $host;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;
           proxy_read_timeout 1h;
       }
   }
   ```

To update, stop the service, extract the new archive over `/opt/acidboy-server`, and start it again.

## Sign-in options

| Option | When to use it |
|---|---|
| Username and password | On by default with Docker (`Auth:Passwords:Enabled`). Nothing to set up. Players create accounts in the emulator, or with closed registration staff create them in the admin dashboard and hand out temporary passwords. See [Authentication](authentication.md#username-and-password) |
| GitHub, Discord, Google | Optional. Players sign in through their browser |
| Developer sign-in | Never on a public server: anyone can sign in as anyone. The server logs a warning if it is on outside Development |

Passwords travel inside HTTPS, which Caddy provides. The emulator warns before sending one over plain
`http://` to an address outside the local network.

### Sign-in with GitHub, Discord or Google

Create an OAuth app at the provider and register `https://<your domain>/auth/callback/<provider>`
(`github`, `discord` or `google`) as its callback URL, then set the client ID and secret. See
[Authentication › OAuth apps](authentication.md#oauth-apps).

Browser sign-in returns to the emulator through a port on the player's own computer. On a Steam Deck,
sign in once from Desktop Mode; the sign-in is then remembered in Gaming Mode too.

## Becoming admin

The [admin dashboard](../admin/dashboard.md) is at `https://<your domain>/admin`. To make yourself its
first Admin, set `ADMIN_BOOTSTRAP` (`Admin:Bootstrap:0`):

- `local:<username>` for a password account. Create the account in the emulator; with registration
  `Closed`, this one name may still register. Then sign in to `/admin` with the same username and password.
- `github:<numeric user id>` for GitHub (`gh api user --jq .id`), with the GitHub OAuth app set up.

Bootstrap identities are always Admins. Make other players Moderators or Admins from the dashboard.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/admin-login.png" alt="Staff sign-in page with username and password, and Sign in with GitHub" width="400"><br><sub>Staff sign-in at <code>/admin</code></sub></td>
    <td align="center"><img src="../../public/screenshots/admin-overview.png" alt="Admin dashboard overview" width="400"><br><sub>The dashboard once you are in</sub></td>
  </tr>
</table>

## Telling players

Give players the address. `acidboy.example.com` is enough: without a scheme the emulator uses
`https://` for a domain, and `http://` only for localhost, IP addresses and `.local` names. In the
emulator they open **Online > Servers > Add a server**. The emulator checks that the address answers as an AcidBoy server
of the same online version before adding it, and shows its name and message of the day.

The server and the emulator must speak the same AcidBoy Online version (`OnlineProtocol.Version`). After
a release that changes it, update the server and tell players to update the emulator.

## Backups

Everything that matters is in PostgreSQL: accounts, friends, matches, records and the audit log.

```sh
docker compose exec -T postgres pg_dump -U acidboy acidboy | gzip > acidboy-$(date +%F).sql.gz
# restore into a fresh volume:
gunzip -c acidboy-2026-12-06.sql.gz | docker compose exec -T postgres psql -U acidboy acidboy
```

Also keep `.env` (the signing key) somewhere safe. Losing the Data Protection keys (the `server-data`
volume) only signs staff out of the dashboard.

## Testing on your own computer

Uncomment the `ports` of the `server` service in `docker-compose.yml` and set `ACIDBOY_DOMAIN=localhost`.
The emulator can then use `http://localhost:8080` (or `http://<this PC's IP>:8080` from another PC in
the network). Caddy serves `https://localhost` with its own certificate, which the emulator doesn't trust.

## Troubleshooting

| Problem | What to check |
|---|---|
| "No AcidBoy server answers at this address" | The address and scheme; `curl https://<domain>/info` should print JSON. A server older than this feature has no `/info` |
| "This server is older/newer than this app" | Update whichever side is behind |
| Caddy has no certificate | DNS points at the machine, ports 80 and 443 are open, then `docker compose logs caddy` |
| The server restarts in a loop | `docker compose logs server`: a missing or short `ACIDBOY_SIGNING_KEY`, or a database password that changed after the database was created (the password is set only when the volume is first created) |
| OAuth sign-in returns an error | The callback URL at the provider must match `https://<domain>/auth/callback/<provider>` exactly |
| Players appear with the proxy's address, or OAuth builds `http://` callbacks | The proxy isn't trusted: see `ReverseProxy` in [Configuration](overview.md#configuration) |
| `/health` says `Unhealthy` | PostgreSQL is down or the connection string is wrong |

The first start logs one failed `SELECT ... FROM "__EFMigrationsHistory"`: the database is empty and
the tables are created right after.

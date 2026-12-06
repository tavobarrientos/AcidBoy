# Admin dashboard

A web dashboard at **`/admin`** for the people who run an AcidBoy server. It is only for staff:
**Admins** and **Moderators**. From it they watch who is online and linked, look into matches and
results, read the lobby chat, moderate players, and manage channels and staff.

<img src="../../public/screenshots/admin-overview.png" alt="The dashboard's Overview: 7 players online, 1 link, 9 accounts, 2 staff, 1 banned, with charts of matches per day, new accounts, how matches ended and the most played games" width="720">

| Page | What it covers |
|---|---|
| This page | Who can get in, setting up the first admin, password accounts, roles |
| [Dashboard pages](pages.md) | A tour of every page, from Overview to the audit log |
| [Moderation](moderation.md) | Kick, mute and ban: what each does to the player, and the audit log |
| [How it's built](implementation.md) | Hosting, the service layer, enforcement, styling |

## Access

| Rule | How it is enforced |
|---|---|
| Staff sign in with **GitHub** | `/admin/login/github` starts the shared GitHub OAuth handler and marks the round trip as an admin sign-in (in the encrypted OAuth state). `/admin/signin-complete` accepts only that, from the GitHub handler (issuer `GitHub`) |
| ... or with a **username and password** | When password accounts are on, the login page has a form posting to `/admin/login/password` (antiforgery token, the same lockout and rate limit as the game's sign-in) |
| Only staff get in | A player who signs in is sent to *Access denied* and gets no dashboard cookie |
| Game tokens never work here | The dashboard runs in its own `/admin` pipeline branch that only reads its own cookie; JWTs are not looked at |
| The developer name-only sign-in never works here | It produces game tokens only |
| Its own session | Cookie `acidboy.admin`: path `/admin`, `HttpOnly`, `SameSite=Strict`, `Secure` (except plain HTTP in Development), 8 hours, not sliding |
| Roles are always current | The `Moderator` and `Admin` policies read the role from the database on every request. Every action re-checks it too, because an open dashboard page (a Blazor circuit) outlives a role change. Removing someone's role locks them out at once, banned staff included |
| Changes are protected | Forms carry an antiforgery token (logout is a POST); actions are limited to 30 per staff member per minute; every change is written to the audit log in the same transaction |

<img src="../../public/screenshots/admin-login.png" alt="Staff sign-in page: username and password, or Sign in with GitHub" width="400">

### Setting up the first admin

With password accounts (the [Docker setup](../server/self-hosting.md#becoming-admin)): set
`Admin:Bootstrap:0` to `local:<username>`, create that account in the emulator (allowed even with
closed registration), then sign in to `/admin` with it.

With GitHub:

1. Create a GitHub OAuth app with the callback `https://<host>/auth/callback/github` (or
   `http://localhost:5280/auth/callback/github` locally).
2. Configure the server, in user-secrets or environment variables:

   ```sh
   dotnet user-secrets set "Auth:Providers:github:ClientId" "<client id>"
   dotnet user-secrets set "Auth:Providers:github:ClientSecret" "<client secret>"
   dotnet user-secrets set "Admin:Bootstrap:0" "github:<numeric GitHub user id>"   # gh api user --jq .id
   ```

3. Open `/admin` and sign in with GitHub.

Bootstrap identities are always Admins: they are promoted at startup and on sign-in. Add more staff
from the **Roles** page. They need a sign-in on record (GitHub or a password account), from the emulator or the dashboard.

### Password accounts

When `Auth:Passwords:Enabled` is on, Admins manage password accounts on the **Players** pages:
- **New password account** (Players) creates an account and shows its temporary password once. With
  closed registration this is how players get accounts.
- **Reset password** (a player with a `local:` login, on their [profile](pages.md#player-profile)) replaces the password with a temporary one,
  shown once, and signs the player out everywhere.

Both are written to the audit log (`PasswordCreate`, `PasswordReset`).

## Roles

| | Moderator | Admin |
|---|---|---|
| Overview, Live, Players, Matches, Leaderboards, Chat | ✓ | ✓ |
| Kick, mute, ban and unban **players** | ✓ | ✓ |
| Moderate other staff | | Moderators only (Admins must be demoted first) |
| Channels: create, edit, reorder, delete | | ✓ |
| Roles: grant and remove Moderator and Admin | | ✓ |
| Audit log | Own actions | Everyone's |

Safeguards:
- nobody can change their own role;
- the last Admin can't be removed;
- nobody can moderate themselves.

<img src="../../public/screenshots/admin-roles.png" alt="Roles page: owner is Admin, joaquin is Moderator with Make Admin and Remove buttons, and a search to add staff" width="720">

On the **Roles** page an Admin sees the current staff, changes their role, and finds a player to promote.

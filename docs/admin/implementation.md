# How the dashboard is built

The [admin dashboard](dashboard.md) is Blazor Server inside `AcidBoy.Server`, styled with Tailwind CSS.
This page is for contributors; see the [Development guide](../development.md) for the rest of the repository.

## Code

| Piece | Where |
|---|---|
| Hosting, sign-in, policies, bootstrap | `Admin/AdminSetup.cs`: `app.Map("/admin", …)` branch with routing, its own authentication, authorization and antiforgery; `MapRazorComponents<App>().AddInteractiveServerRenderMode().RequireAuthorization("Moderator")` |
| All queries and actions | `Admin/AdminService.cs`. Each public method calls `ActorAsync`, which clears the change tracker, re-reads the actor and checks the role |
| Pages and UI pieces | `Admin/Components/Pages/*.razor`, `Admin/Components/Ui/*.razor` (cards, badges, tables, charts) |
| Page base class | `AdminPage`: `RunAsync` for actions (shows refusals as a message), `RefreshAsync` for timers, one database operation at a time per page |
| Result descriptions | `Admin/ResultText.cs` |
| Enforcement | `ModerationCache` (bans on every API request), `TokenService.RevokeAllAsync`, `LobbyState.KickFromLobbyAsync`/`DisconnectAccountAsync`/`SetMute`, `LinkRelay.EndMatchesFor` |

## Styling

Tailwind CSS **v4** through the **standalone CLI**, so no Node is needed:

| What | Where |
|---|---|
| Source | `Admin/Styles/admin.css` (`@import "tailwindcss"`, `@source "../Components"`, an `@theme` with the AcidBoy teal) |
| Output | `wwwroot/admin.css`, generated, git-ignored, served fingerprinted as a static asset |
| Build step | The `AcidBoyTailwind` MSBuild target in `AcidBoy.Server.csproj` |

The build step:
1. downloads the CLI for the current OS into `obj/tailwind/<version>/`, pinned by `TailwindVersion`;
2. verifies its pinned SHA-256 and deletes it on a mismatch;
3. runs it whenever a `.razor` or the CSS source changes.

To change version, update `TailwindVersion` and the per-platform `TailwindSha256` values from the
release's `sha256sums.txt`. Offline, build with `-p:AcidBoySkipTailwind=true` to keep the last
generated CSS.

## Layout and themes

The layout is responsive: a sidebar on wide screens, a scrolling top menu on phones. It also follows
the system light or dark mode.

<table>
  <tr>
    <td align="center"><img src="../../public/screenshots/admin-overview-light.png" alt="The Overview page in light mode" width="480"><br><sub>Light mode</sub></td>
    <td align="center"><img src="../../public/screenshots/admin-phone.png" alt="The Live page on a phone: the menu becomes a scrolling bar at the top" width="200"><br><sub>On a phone</sub></td>
  </tr>
</table>

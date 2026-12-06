# Moderation

Moderators and Admins act on a player from their [profile](pages.md#player-profile). Every action takes
effect at once, wherever the player is.

## Taking an action

1. Find the player on **Players**, or follow their name from **Live**, **Chat** or a match.
2. Type a **reason**. The player sees it, and it is kept in the audit log.
3. Pick a **duration** for a mute or a ban: 10 minutes, 1 hour, 1 day, 7 days, 30 days or permanent.
4. Press the action. A ban asks you to confirm, naming the duration.

<img src="../../public/screenshots/admin-moderation.png" alt="A player's moderation panel: the reason Scam trade offers in #pokemon-gen1, a duration of 7 days, and the Confirm ban (7 days) and Cancel buttons" width="720">

## What each action does

| Action | Effect on the player, immediately |
|---|---|
| **Kick** | Removed from their channel or room: "You were removed from the lobby by a moderator: <reason>". They stay online |
| **Mute** | Chat is refused: "You are muted until …". They are told when muted and when a moderator unmutes them; a timed mute just runs out |
| **Ban** | Told why (pop-up). All refresh tokens revoked, live access tokens stop working, the lobby connection closes about 1 s later, and any relayed link ends as **Moderated**. Signing in is refused with the reason and end date until the ban expires |
| **Unmute / Unban** | Back to normal (an unbanned player signs in again) |

Muted players carry a **Muted** badge on **Live** and **Players**. A banned player's profile shows the ban,
its reason and its end, and **Unban** takes the place of **Ban**:

<img src="../../public/screenshots/admin-player-banned.png" alt="A banned player's profile: a Banned badge, Banned until in 6 days with the reason, an Unban button, and the ban in the moderation history" width="720">

How a ban reaches every part of the server is described in
[Authentication › Bans](../server/authentication.md#bans).

## Who can moderate whom

- Moderators and Admins can moderate **players**.
- Admins can also moderate **Moderators**. An Admin must be demoted to Moderator before anyone can act on them.
- Nobody can moderate themselves.

Removing a staff member's role locks them out of the dashboard at once, because the role is read from the
database on every request ([Access](dashboard.md#access)).

## The audit log

Each action is written to the audit log in the same transaction as the change, with the staff member, the
player, the reason and details such as the end of a ban. The player's profile lists the actions on them
under **Moderation history**, and a match page lists those taken during the match.
The [Audit log](pages.md#audit-log) page shows everything: Admins see everyone's actions, Moderators their own.

Staff are limited to 30 actions per minute each.

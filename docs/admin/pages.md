# Dashboard pages

Every page of the [admin dashboard](dashboard.md), in the order of its menu. Moderators see all of them
except **Channels** and **Roles**, which are for Admins, and see only their own actions in the
**Audit log** ([Roles](dashboard.md#roles)).

The screenshots come from a test server with a handful of players.

## Overview page

What the server looks like right now, and over the last 30 days. Refreshes every 5 s.

- **Now:** players online, in a lobby and linked; accounts, staff and banned accounts.
- **Charts:** matches per day and new accounts per day.
- **How matches ended:** clean, dropped connection, timeout, moderated and so on
  ([Link relay › How a match ends](../server/relay.md#how-a-match-ends)).
- **Most played games**, by cartridge title.
- **Win-detection coverage:** how many linked matches were in games AcidBoy can score, and the
  **popular games without win detection**, the best candidates for the next
  [result tracker](../emulator/win-detection.md).

<img src="../../public/screenshots/admin-overview.png" alt="Overview page with counts, charts of matches and new accounts per day, how matches ended and the most played games" width="720">

## Live

Everything happening on the server at this moment. Refreshes every 2 s.

- **Linked now:** each link the relay is carrying, with both players, when it started, the traffic so far
  and a link to its match page.
- **Online:** everyone connected, with their game and lobby, and badges for **Linked** and **Muted**.
- **Channels and rooms:** each one with its members and how many recent chat messages it holds, linking to
  [Chat](#chat). Private rooms show their invite code.

<img src="../../public/screenshots/admin-live.png" alt="Live page: one link between rei and priya with its traffic, seven players online with their games, and the channels and a private room with their members" width="720">

## Players

Search by name or account id. Each row shows the role, whether the player is online, muted or banned,
when they were last seen and when they joined. With password accounts on, Admins can also create an
account here ([Password accounts](dashboard.md#password-accounts)).

<img src="../../public/screenshots/admin-players.png" alt="Players page: the New password account form, a search box, and a list of players with role, status badges such as Online, Muted and Banned, last seen and joined" width="720">

## Player profile

One player:

- **Account:** id, sign-ins (`local:`, `github:` and so on), when they joined and were last seen, where
  they are now, friends, and any ban or mute with its reason and end.
- **Moderation:** kick, mute, ban and unban ([Moderation](moderation.md)), and **Reset password** for a
  password account.
- **Records:** wins, losses, draws and rounds per game.
- **Recent matches** with their results, and the **moderation history**: every staff action on this player.

<img src="../../public/screenshots/admin-player.png" alt="A player profile: account details, the moderation panel, and records per game" width="720">

## Matches

Every relayed link, newest first. Filter by player, game, outcome (has a winner, draw, no winner, linked
now) and dates. Each row shows the players (the winner in bold), game, score, when, length and how it
ended.

<img src="../../public/screenshots/admin-matches.png" alt="Matches page: filters, and a list of matches with players, game, score, when, length and how each ended" width="720">

## Match

One match:

- **Result:** the winner and the score.
- **Players:** both players with their game and ROM SHA-1, and whether they ran the same ROM.
- **Timeline:** challenge accepted, both connected, winner decided, ended, and **by whom**; then the
  length, the bytes relayed and the lobby.
- **Results:** every round, set and trade, marked **Verified**, **One side only** or **Reports differ**.
  For a disagreement, both players' versions are shown. Only verified results count
  ([Data model › Match outcomes](../server/data-model.md#match-outcomes)).
- Staff actions on either player during the match.

<img src="../../public/screenshots/admin-match.png" alt="A finished match: lena won 0-1; round 1 is marked Reports differ, with both players' versions, and round 2 Verified" width="720">

A match still in progress says **Linked now**, and its traffic grows as you watch:

<img src="../../public/screenshots/admin-match-live.png" alt="A match in progress between rei and priya: Linked now, still being played, both connected, 190 KB relayed" width="720">

## Leaderboards

Pick a game to see its ranking: wins, losses, draws, win rate and rounds won, the same as players see in
the emulator ([Data model › Leaderboards](../server/data-model.md#leaderboards)).

<img src="../../public/screenshots/admin-leaderboards.png" alt="Leaderboards page: game tabs and the Tetris ranking with wins, losses, draws, win rate and rounds won" width="720">

## Chat

The last 50 messages of every open channel and room. Chat is never written to disk, so this is all the
server knows. Refreshes every 3 s.

<img src="../../public/screenshots/admin-chat.png" alt="Chat page: the list of channels and rooms with message counts, and the Pokémon Gen 1 channel's messages" width="720">

## Channels

*Admins only.* The public lobbies players pick from in the emulator.

- **Create** one with an id (2-32 lowercase letters, digits and dashes), a name and a description.
- **Edit** its name and description, or **move** it up and down the list.
- **Delete** it. Players inside are moved out and told why.

<img src="../../public/screenshots/admin-channels.png" alt="Channels page: General, Pokémon Gen 1, Pokémon Gen 2 and Tetris with their player counts, order arrows, Edit and Delete buttons, and the New channel form" width="720">

## Roles

*Admins only.* The current staff, with buttons to make them Admin or Moderator or remove them, and a search
to promote a player. See [Roles](dashboard.md#roles) for what each role may do.

<img src="../../public/screenshots/admin-roles.png" alt="Roles page with the current staff and a search to add staff" width="720">

## Audit log

Every staff action, newest first: who did what to whom, when, with the reason and details. Sign-ins to the
dashboard and bootstrap promotions are recorded too.

<img src="../../public/screenshots/admin-audit.png" alt="Audit log: owner promoted joaquin to Moderator, banned trader99 with a reason and end date, muted sasha, signed in, and was promoted to Admin by the bootstrap list" width="720">

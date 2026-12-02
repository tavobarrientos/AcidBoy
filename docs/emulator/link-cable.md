# Link cable

AcidBoy links two Game Boys for trading, battles and versus games in three ways:

| Mode | How | Where |
|---|---|---|
| Two games in one window | Menu → Link cable → Two games in this window | `LocalLink` (core) |
| Direct network | Menu → Link cable → Host / Join (TCP, port 5738) | `NetworkLink` over TCP |
| AcidBoy Online | Challenge a player in the lobby | `NetworkLink` over the server's WebSocket relay |

## Two games in one window

Pick a second ROM and both run side by side:
- **Control:** player 1 (keyboard and player-1 controllers) plays the outlined game, and **F2** switches sides. A player-2 controller plays the other game.
- **Sound:** you hear the game you control.
- **Same game twice:** linking a game with itself (for example to trade between two saves) keeps the second save in `<rom>.2.sav`.

The two consoles run in 8 slices per frame, so they are never more than about 2 ms of game time apart.

<img src="../../public/screenshots/link-cable-local.png" alt="A Game Boy game and a Game Boy Color game linked side by side; the outlined one is controlled by player 1" width="720">

## Network link (`Link/NetworkLink.cs`)

`NetworkLink` connects two AcidBoy instances over any byte stream: a TCP socket for direct play, or
a WebSocket stream to the [relay](../server/relay.md) for AcidBoy Online.

### Lockstep

Each side counts the dots it has emulated since the cable was plugged in (`LocalTime`) and reports
it to the partner after every slice (`Time` message). A side may only run while it is less than
`MaxLead` ahead of the partner's last reported time.

| Setting | `MaxLead` | Use |
|---|---|---|
| Network sync: LAN | Half a frame | Direct play on a local network |
| Network sync: Internet | 4 frames | High-latency direct play; always used online |

Three rules keep games such as Pokémon's Cable Club correct at any lead:

1. **Transfers are timestamped.** The master's byte carries the emulated time its transfer started,
   and the partner applies it exactly when its own console reaches that time, never earlier. A byte
   applied "early" would find the partner's game not yet listening, and would be lost.
2. **A listening side stays close.** While a game waits for the partner's clock (serial port armed
   with the external clock), it may run only `ListeningLead` (half a slice, about 1 ms of game
   time) ahead of the partner. Games treat a long silence as "nobody is sending" and change roles.
   Running far ahead, a side would give up on a byte the partner sent in time, both would become
   masters, and the link would hang.
3. **Answers don't wait for a frame.** Games exchange hundreds of bytes one at a time. The network
   thread applies transfers and replies itself whenever the console is between frames, so a byte
   costs a network round trip, not a frame.

If the master's 8 bits finish before the reply arrives, the master pauses (`Serial.WaitingForLink`)
until it does. The other side shows why it is waiting (see [Status](#status-on-screen)).

### Wire protocol (version 4)

Each message is a type byte followed by its payload. Integers are little-endian.

| Type | Message | Payload | Sent when |
|---|---|---|---|
| 1 | `Hello` | `u16 version`, `u8 length`, UTF-8 game title, 20-byte ROM SHA-1 (zeros without a game) | On connect |
| 2 | `Time` | `i64` dots emulated | After every slice |
| 3 | `Transfer` | `i64` emulated time the transfer started, `u8` data | The master starts a transfer |
| 4 | `Reply` | `u8` data | Answer to a `Transfer` |
| 5 | `Bye` | — | Unplugging (a clean disconnect) |
| 6 | `Activity` | `u8`: 0 running, 1 paused, 2 in menu, 3 no game | When it changes |
| 7 | `Ping` | — | After 1 s without sending anything |

The version is checked first, so a different version is refused with a clear message instead of
misreading the payload. Bump `ProtocolVersion` whenever the format changes.

| Version | Change |
|---|---|
| 2 | `Hello` carries the ROM SHA-1 |
| 3 | `Activity` and `Ping` |
| 4 | `Transfer` carries its emulated time |

### Liveness

Every message counts as a sign of life, and `Ping` fills the gaps while a side is paused or in a menu.
- **After 4 s of silence** the partner counts as lagging: "X is not responding (5s)...".
- **After 20 s** (`UnresponsiveTimeout`) the link closes with "The other player stopped responding".

Disposing a link sends `Bye`, then closes the stream on a background task, because a WebSocket close
waits for the server's answer.

### Status on screen

| Where | Shows |
|---|---|
| Bottom-right indicator | Green "Linked: X", yellow "Connecting link...", red "X: no answer" |
| Top-left while stalled | "X is in the menu; waiting...", "X paused the game", "X has no game loaded", "X is not responding (Ns)" |
| Notification when it ends | "X unplugged the link cable", or the error |
| Console log | Every link event with a timestamp (`link: starting / linked with / closed / partner stopped answering`) |

<img src="../../public/screenshots/online-linked.png" alt="A linked game with the green 'Linked: Misty' indicator in the bottom-right corner" width="400">

### Threading

All public methods are called from the main thread. The read thread queues messages for `Poll()`,
which must run every loop iteration, even while paused or in a menu. The `_emulation` lock guards
the console's serial port and the link's clock. The main thread holds it while emulating a slice;
the read thread takes it with `TryEnter` only, to apply transfers between frames.

## Direct network play

<img src="../../public/screenshots/link-cable-menu.png" alt="Link cable menu: two games in this window, host, join, port and network sync" width="400">

1. One player chooses **Host network game**. The menu shows this PC's addresses; the default port is 5738.
2. The other chooses **Join network game...** and types `192.168.1.5`, `name:port` or `[ipv6]:port`.
3. Allow AcidBoy through the firewall when asked. Over the internet the host must forward the port,
   or you can use [AcidBoy Online](online-client.md) instead, which needs no port forwarding.

Fast forward is off while linked. Opening the menu or pausing freezes both games (the partner is
told why); the online chat does not pause anything. Reloading or resetting a game keeps the cable
plugged in, but the other game will usually lose track of the link, as on real hardware.

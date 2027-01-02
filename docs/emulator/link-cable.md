# Link cable

AcidBoy links two Game Boys, or two Game Boy Advances, for trading, battles and versus games in these ways:

| Mode | How | Where |
|---|---|---|
| Two games in one window | Desktop: Menu → Link cable → Two games in this window | `LocalLink` (`AcidBoy.GB.Link`) |
| Two games on one phone | Mobile: Pause → Link cable → Two games on this phone | `LocalLink` in `EmulatorHost` |
| Direct network | Menu → Link cable → Host / Find / Join (TCP, port 5738); phones and computers mix | `NetworkLink` over TCP |
| Bluetooth | Mobile: Pause → Link cable → Host / Find a phone over Bluetooth (GBA games: the same game on both phones, fast link only) | `NetworkLink` over Bluetooth LE |
| AcidBoy Online | Desktop: Menu → Online; mobile: Pause → Online. Challenge a player in the lobby (GBA games: the same game on both sides, fast link only) | `NetworkLink` over the server's WebSocket relay |

Both ends must be the same console family: a Game Boy (or Game Boy Color) game links with a Game Boy game, a Game
Boy Advance game with a Game Boy Advance game. Two players at most.

The link code is shared by both apps and lives in `src/AcidBoy.Client/Link`: `NetworkLink` (the protocol),
`LinkStepping` (how a linked frame runs), `LinkDiscovery` (finding hosts on the LAN) and `PacketStream` (a
stream over small packets, for Bluetooth). Every network kind is the same `NetworkLink` over a different stream,
so a phone and a computer link exactly as two computers do.

The link code knows no console. It drives any emulator with a link port, Core's `ILinkPort` (`Link.cs`):
- **Clock:** the port runs in slices of its own cycles (`RunCycles`, `Cycles`) and says how long a frame and a
  second are (`CyclesPerFrame`, `CyclesPerSecond`: 70224 and 4194304 dots on the Game Boy, 280896 and 16777216 on
  the GBA). Every slice, lead and timeout below is a fraction of those.
- **Transfers:** words move as `LinkWord`s (data plus 8, 16 or 32 bits). The console that clocks a transfer calls
  its cable's `ILinkCable.TransferStarted`; the partner's `Receive` answers with its own word, which comes back
  through `SetReply`, before or after the transfer's bits run out (`WaitingForLink` until then).
- **Players:** the cable numbers the ends (`PlayerId`): 0 is the parent (the local link's first console, the
  network host), 1 the child.

`GameBoy` is an `ILinkPort` through its `Serial` port (8-bit words; a Game Boy that isn't armed still answers with
the byte in SB). `GameBoyAdvance` is one through its serial port.

## Game Boy Advance link modes

| Mode | Words | Who clocks | Used by |
|---|---|---|---|
| Multiplayer | 16 bits, every unit gets every unit's word | The parent (player 0) | Pokémon's Cable Club, most 2-4 player games |
| Normal 8-bit | 8 bits | Either side, with its internal clock | Some games, Game Boy-style transfers |
| Normal 32-bit | 32 bits | Either side, with its internal clock | Some games |

UART and JOY Bus modes keep their register values but transfer nothing. Absent players read 0xFFFF, so with two
consoles a game sees players 2 and 3 as missing.

**What Multiplayer needs:** both consoles must run games that speak the same link code, which in practice means the
same game (two copies of Pokémon Emerald, say) or games made to link with each other. Each side needs its own
cartridge: MultiBoot (playing from one cartridge) isn't supported.

**Latency:** a Multiplayer parent waits (`WaitingForLink`) until the child's word is back, so on a classic network
link every transfer costs a network round trip. Pokémon Emerald sends about 9 words a frame once linked, so full
speed needs round trips of about 2 ms or less: a phone linked to a desktop through USB (`adb reverse`) measured 2 ms
per word and ran at full speed, while a phone on Wi-Fi reaching the desktop through a router measured about 18 ms per
word, and the Cable Club crawled at 3 frames a second. That is why two copies of the same GBA game link
[mirrored](#mirrored-links-the-same-game): latency then costs input lag, not speed. Different GBA games still
link classic over a direct network link. AcidBoy Online and Bluetooth link GBA games only mirrored
([links that require mirroring](#links-that-require-mirroring)).

## Two games in one window

Pick a second ROM and both run side by side:
- **Control:** player 1 (keyboard and player-1 controllers) plays the outlined game, and **F2** switches sides. A player-2 controller plays the other game.
- **Sound:** you hear the game you control.
- **Same game twice:** linking a game with itself (for example to trade between two saves) keeps the second save in `<rom>.2.sav`.

The two consoles run in 8 slices per frame, so they are never more than about 2 ms of game time apart. Both games
must be the same console family; with Game Boy Advance games the window shows two 240x160 screens.

With Game Boy Advance games `LocalLink` also keeps the two clocks in step (`KeepsTime`): the parent runs each slice
and the child follows its clock, and a word reaches the child at the cycle the parent sent it, not wherever the child
happens to be. Emerald's Cable Club sends several Multiplayer words per frame and checks each one, so two words
landing in the same child slice break the link. When the child is already past that cycle (a long DMA copy, say),
the word arrives at once and the child's clock is counted that much ahead from then on, so the next word keeps the
parent's spacing instead of coming early. Game Boy links keep the plain slice interleave.

<img src="../../public/screenshots/link-cable-local.png" alt="A Game Boy game and a Game Boy Color game linked side by side; the outlined one is controlled by player 1" width="720">

## Two games on one phone

The mobile app's `EmulatorHost` runs the second game itself (`AttachPartner`), with the same 8 slices per frame
as the desktop (`LinkStepping.RunLocalFrame`):
- **Screen:** split in two. In landscape the games sit side by side; in portrait they are stacked, and the top
  half is turned round so two players can sit facing each other with the phone between them.
- **Control:** each half has its own touch buttons. Controllers take player 1 and player 2 in the order they are
  first used; with two connected, the touch buttons step aside (if **Hide with a controller** is on).
- **Sound:** tap a picture to hear that game; its bezel turns lime.
- **Same game twice:** the second copy keeps its own save, `saves/<sha1>.2.sav`.

## Network link (`Link/NetworkLink.cs`)

`NetworkLink` connects two AcidBoy instances over any byte stream: a TCP socket for direct play, a
Bluetooth LE connection between phones, or a WebSocket stream to the [relay](../server/relay.md) for AcidBoy
Online.

### Free running

Two Game Boys joined by a cable run on their own clocks: one can be on the title screen while the other plays.
AcidBoy does the same. A game **uses the cable** while a transfer is requested (`TransferRequested`: SC bit 7 on the
Game Boy), a word is on its way, or it touched the port within the last second of its own clock (`IdleCycles`). Each side tells the other when its use starts and stops
(`InUse` message). Until **both** games use the cable, neither waits for the other: each counts the partner's clock
as level with its own (an offset that follows the partner), so lockstep later starts with nobody behind. A game
listening alone, like Tetris's title screen waiting for a second player, has nobody to wait for either.

A word sent while the other game is not listening is lost, as on real hardware: the other game reads it as nobody
answering.

### Lockstep

While both games use the cable (`Synced`), each side counts the cycles it has emulated since the cable was plugged in
(`LocalTime`) and reports it to the partner after every slice (`Time` message). A side may only run while it is less
than the lead ahead of the partner's last reported time. Each side sends the lead it wants (`MaxLead`, in a `Lead`
message) and both run with the larger one.

Slices are an eighth of a frame (`SliceCycles`), and `MaxLead` is in the console's cycles; unless set, it is half a
frame. The apps set it with `LinkStepping.MaxLead(internet, cyclesPerFrame)`.

| Setting | `MaxLead` | Use |
|---|---|---|
| Network sync: LAN | Half a frame | Direct play over a wired network |
| Network sync: Internet | 4 frames | High-latency direct play; always used online and by phones |

The lead must cover a round trip: a side that runs out of lead waits for the partner's next `Time`. Half a frame
(about 8 ms) is shorter than a Wi-Fi round trip (5-30 ms, with spikes), so two consoles on the LAN setting over
Wi-Fi both crawl, at about 40% speed with gaps in the sound, and even at full average speed a side that keeps
running out of lead stalls on almost every frame. The mobile app therefore always asks for 4 frames, and has no
Network sync setting. Since both sides use the larger lead, a desktop on the LAN setting linked with a phone runs
with 4 frames too. Between two computers over Wi-Fi, choose **Network sync: Internet** on either one.

Three rules keep games such as Pokémon's Cable Club correct at any lead:

1. **Transfers are timestamped.** The master's word carries the emulated time its transfer started,
   and the partner applies it exactly when its own console reaches that time, never earlier. A word
   applied "early" would find the partner's game not yet listening, and would be lost. On the Game Boy Advance a
   child (or a player 1 armed with the external clock) follows the parent's clock with no lead while both games
   use the cable, as on a local cable: running ahead, each word would find it a different amount past its time, and
   Emerald gives up on words that come unevenly. A word that still finds it past its time (one long DMA or BIOS call)
   moves its clock by that much, so the next word keeps the sender's spacing; if it is far past (an HLE BIOS call runs
   with IRQs off), it waits a little longer (`LateGrace`, 2,048 cycles) so the game reads the last word first. A
   master waiting for its own reply takes the partner's word at once: its clock can't move until it does.
2. **A listening side stays close.** While a game waits for the partner's clock (`Listening`: the Game
   Boy's serial port armed with the external clock, a GBA child), it may run only `ListeningLead` (half
   a slice, about 1 ms of game time) ahead of the partner (a GBA player 1 none, see rule 1). Games treat a long silence as "nobody is sending" and change roles.
   Running far ahead, a side would give up on a byte the partner sent in time, both would become
   masters, and the link would hang.
3. **Answers don't wait for a frame.** Games exchange hundreds of words one at a time. The network
   thread applies transfers and replies itself whenever the console is between frames, so a word
   costs a network round trip, not a frame.

If the master's bits finish before the reply arrives, the master pauses (`ILinkPort.WaitingForLink`)
until it does. The other side shows why it is waiting (see [Status](#status-on-screen)).

### Mirrored links (the same game)

When both sides run the same ROM (`SameRom`), Game Boy or Game Boy Advance, and both offer it, a network link runs **mirrored**
(`NetworkLink.Mode == LinkMode.Mirrored`): each device runs **both** consoles on a `LocalLink`, which is
deterministic, and the network carries only the players' buttons. Each player sees and hears their own console; the
partner's runs hidden. The code is in `NetworkLink.Mirror.cs`.

A side offers it (bit 0 of `Hello`'s flags, sent again whenever it changes) when `AllowMirroring` is on (the apps'
"Network link" setting), it has a `MirrorPartnerFactory`, and its console can save states (`ISaveStates`). Otherwise
the link is **classic**: the per-word lockstep above, unchanged.

Game Boy games mirror the same way: the GB core's states restore exactly (they keep the buttons held and a byte's
answer already received), and its hash leaves out the picture painted with the host's palette. Game Boy links never
require mirroring, so `RequireMirroring` only makes GBA links offer it whatever the setting, and different Game Boy
ROMs (Pokémon Red and Blue) link classic, as before. A partner state that won't load, such as one from a player who
forced another hardware model, is declined and the link stays classic. A classic Game Boy link shows no mode in its
status; a mirrored one says "Fast link, input delay N frames".

<img src="../../public/screenshots/link-cable-fast.png" alt="A Game Boy Advance test ROM linked over the network, with 'Linked: GBA Tests (Fast link, input delay 3 frames)' in the bottom-right corner" width="400">

**Start.** As soon as both offer it and both have their game attached:
1. Each side waits for the answer to a word its console sent on the classic link, if any (the partner answers every
   word it got before its own state; one it never got reads as unplugged), unplugs its console from the classic
   cable and stops running it.
2. It switches its console to a `SessionClock` (Core) that starts at its local time and moves with the console's
   cycles, then takes the console's state (in that order: the cartridge clock's offset is saved relative to the clock
   it follows), and sends it Brotli-compressed with the clock's base in `State` messages of at most 16 KB.
3. Each side builds the partner's console with `MirrorPartnerFactory` (the apps use
   `EmulatorSession.CreateCopy`), puts it on the partner's session clock and only then loads the state. Both
   devices join the two consoles on a fresh `LocalLink`, the host's console as the parent (player 0).
4. The host sends one probe it doesn't count (over Bluetooth it waits behind the rest of the state), then measures
   ten round trips (`Probe`/`ProbeReply`, one after another), chooses the **input delay** D from
   the slowest and sends it (`Delay`); the joiner uses the host's value. D is the frames a message takes one way,
   rounded up, plus one, between 1 and 12: 3 at 20 ms one way, 6 at 80 ms, 10 at 150 ms, 12 from about 185 ms. The
   cap is 12 because a relay adds up to about 200 ms one way. The slowest, not the fastest:
   a phone on Wi-Fi measured 3 ms round trips at best but spikes to 77 ms, and with D from the fastest (2 frames)
   every spike stalled the game (a Cable Club battle ran at 55.8 fps). Probe answers wait for the joiner's next
   `Poll`, so D can come out a frame above the formula (7 at 80 ms in the tests).
5. Each side sends empty buttons for frames 0 to D-1, which says it is ready.

A side that can't load the partner's state (one device uses Nintendo's BIOS and the other the built-in one, say), or
no longer offers mirroring, answers `Decline` instead. No mirrored frame runs before the partner's first buttons
arrive, so both sides go back to the classic link and stay classic on that connection.

**Frames.** `RunMirroredFrame(ownButtons, out complete)` sends this player's buttons for frame F + D (once per
frame; a retry keeps them), waits up to 8 ms for the partner's buttons for frame F, then runs both consoles one
frame with `LinkStepping.RunLocalFrame`, each with its player's buttons, and drops the hidden console's sound. It
returns false when it had to wait: nothing ran (`Stalled`). The buttons for a frame must arrive within D frames of
being sent, so a link keeps full speed while the one-way latency is under D frames: with D at most 12, up to about
200 ms one way. Beyond that each side runs at most 2 x 12 frames per round trip: 48 frames a second at 250 ms one
way, 80% of full speed. Unpaced, in-memory tests of a Multiplayer program run 120 frames at about 175 frames a second
with 20 ms each way and 97 with 80 ms (classic: 5 and 1.3).

**Start progress.** `MirrorStartProgress` goes from 0 to 1 while the session starts: the bytes of both states sent
and received out of their total. It is 1 once frames run and 0 with no session. `LinkModeText.For(link)` shows it as
"Starting fast link... 45%". The state goes out from a thread of its own, in 2 KB chunks, so the app's thread never
waits on a slow stream (a 66 KB state at 20 KB/s held a `Poll` for 3.3 s before); the probes, the delay and the first
buttons follow it.

**Time sync.** Each `Input` also says how far ahead of its partner the sender seems (its frame minus the frame the
partner ran when it sent its last buttons). Both sides see the same value when in step; a side ahead by a frame or
more holds back 8 ms, at most once every 10 frames, so the two don't take turns stalling.

**Out of step.** After every 60th frame each side hashes both consoles (`StateHash`, which leaves out host-only
audio state) and sends the hashes (`Hash`). Different hashes for a frame end the session and the link with "The two
games went out of step". Each player keeps playing their own console, as if the cable were pulled.

**Ending.** A desync, a `Bye`, a lost connection or attaching another console (a reset, another game: the partner's
copy of this console would no longer match) ends the session: the partner's copy is dropped, and this side's console
goes back to the host's clock and runs on alone. Resetting or loading another
game while mirrored therefore closes the link. While mirrored, the cartridge clock follows emulated time, so a session
that ran below full speed leaves it behind real time by the time lost (about 7 seconds over a Cable Club battle at
150 ms one way, none at Wi-Fi latencies). When the session ends, a GBA game's clock catches up with the host's. A
Game Boy game's clock counts emulated time anyway, so it stays that much behind.

### Links that require mirroring

Online and over Bluetooth a classic GBA link would run at 1 to 3 frames a second, so both apps set
`RequireMirroring` on both ends of those links. Then, on a GBA link (Game Boy links ignore it):
- The side always offers mirroring, even with the "Classic only" setting (`AllowMirroring` off). It still needs a
  `MirrorPartnerFactory`. Set both before attaching the console.
- The classic lockstep never runs: until the session starts, `Run` runs nothing and reports `Stalled`.
- Once both sides announced their game (bit 1 of `Hello`'s flags: a console is attached), each checks the same
  facts: the same ROM, and both offer mirroring. If not, both close with `NetworkLink.NeedsSameGame`, "Online and
  Bluetooth GBA links need the same game on both sides".
- A `Decline` closes both sides with `NetworkLink.MirrorDeclined`, "The fast link couldn't start on one of the two
  devices", instead of going back to classic.

A side that finds the partner already gone checks the same facts, so both players see the same reason.

**Privacy.** The partner's copy is an in-memory console with a cartridge of its own and no save path: it never writes
a `.sav`, a state, a screenshot or a cover. Save states stay off while linked, as before.

**Same settings.** Both devices must emulate the partner's console the same way: the same BIOS (checked when the
state loads) and the same core options. They should also run the same AcidBoy version: a change to the GBA core's
behaviour between versions (the protocol version doesn't change with it) makes the two copies differ, which ends the
link as out of step. The apps both use 48,000 Hz sound, and `StateHash` leaves the audio
resampler out anyway.

### Wire protocol (version 8)

Each message is a type byte followed by its payload. Integers are little-endian. Times and leads are in the
console's own cycles (Game Boy dots, GBA cycles). A word is `u32` data then `u8` bits (8, 16 or 32).

| Type | Message | Payload | Sent when |
|---|---|---|---|
| 1 | `Hello` | `u16 version`, `u8` family (0 Game Boy, 1 Game Boy Advance, 0xFF no game yet), `u8` flags (bit 0: offers a mirrored link; bit 1, since version 8: a console is attached), `u8 length`, UTF-8 game title, 20-byte ROM SHA-1 (zeros without a game) | On connect, and again when the family or flags change |
| 2 | `Time` | `i64` cycles emulated | After every slice |
| 3 | `Transfer` | `i64` emulated time the transfer started, word | The master starts a transfer |
| 4 | `Reply` | word | Answer to a `Transfer` |
| 5 | `Bye` | — | Unplugging (a clean disconnect) |
| 6 | `Activity` | `u8`: 0 running, 1 paused, 2 in menu, 3 no game | When it changes |
| 7 | `Ping` | — | After 1 s without sending anything |
| 8 | `Lead` | `i64` cycles this side wants to be allowed ahead | After `Hello`, when the setting changes, and when a console with another frame length is attached |
| 9 | `InUse` | `u8`: 1 while this side's game uses the cable, 0 after a second without | When it changes |
| 10 | `State` | `u32` total, `u32` offset, `u16 n`, n bytes: one chunk of the payload, in order. Payload: `u8` version (1), `i64` start (UTC ticks), `i16` UTC offset (minutes), `i64` start cycles, then the console's state (Brotli) | Starting a mirrored session |
| 11 | `Input` | `i32` frame, `u16` buttons (one bit per `Button`), `i8` how many frames the sender seems ahead | Every mirrored frame (for frame + D) |
| 12 | `Hash` | `i32` frame, `u64` player 0's state hash, `u64` player 1's | After every 60th mirrored frame |
| 13 | `Probe` | `i64` stamp | The host, measuring round trips at the start |
| 14 | `ProbeReply` | the `Probe`'s stamp | Answer to a `Probe` (from `Poll`, never the read thread) |
| 15 | `Delay` | `u8` input delay in frames | The host, once it has chosen it |
| 16 | `Decline` | — | A side that won't or can't run the mirrored session |

The version is checked first, so a different version is refused with a clear message instead of
misreading the payload. Bump `ProtocolVersion` whenever the format changes.

The family comes from the app (`Host`, `Join` and `Connect` take it), or else from the console attached when the
connection is made. A side refuses a `Hello` of the other family, and closes with "The other player is playing a
Game Boy Advance game; the link cable only joins two games of the same console". When a game of a family this side
hasn't announced yet is attached (both sides may have connected with no game), it sends `Hello` again: the partner
checks the family again and refuses the other one, and this side checks the partner's, so neither links two
families. The server's relay
needs no change: `Bye` is still the lone byte 5.

| Version | Change |
|---|---|
| 2 | `Hello` carries the ROM SHA-1 |
| 3 | `Activity` and `Ping` |
| 4 | `Transfer` carries its emulated time |
| 5 | `Lead`: both sides run with the larger lead. `InUse`: the games run freely until both use the cable |
| 6 | Any console: `Hello` carries the family; `Transfer` and `Reply` carry a word (`u32` + bits); `Time` and `Lead` count the console's own cycles |
| 7 | Mirrored links: `Hello` carries flags; `State`, `Input`, `Hash`, `Probe`, `ProbeReply`, `Delay` and `Decline` |
| 8 | The input delay goes up to 12 frames (a version 7 joiner would wait forever on a `Delay` above 8); `Hello`'s flags bit 1: a console is attached |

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
| Link status (GBA, `LinkModeText`) | "Starting fast link... 45%", "Fast link, input delay N frames" or "Classic link" |
| Notification when it ends | "X unplugged the link cable", or the error |
| Console log | Every link event with a timestamp (`link: starting / linked with / closed / partner stopped answering`) |

<img src="../../public/screenshots/online-linked.png" alt="A linked game with the green 'Linked: Misty' indicator in the bottom-right corner" width="400">

### Threading

All public methods are called from one thread: the desktop's main thread, or the mobile app's emulation
thread (`EmulatorHost` takes its own lock around every call). Probe answers are written from that thread and the
`State` chunks from a thread of their own, never from a read thread: two read threads each blocked writing to a full
pipe would wait for each other. The read thread queues messages for `Poll()`,
which must run every loop iteration, even while paused or in a menu. `EmulatorHost` keeps polling every 16 ms
while paused, so heartbeats keep flowing and the partner sees "paused". The `_emulation` lock guards the
console's link port and the link's clock. The emulating thread holds it while emulating a slice; the read
thread takes it with `TryEnter` only, to apply transfers between frames. So a port's `Receive` and `SetReply` may be
called from the read thread, always between slices (never during `RunCycles`); `LocalLink` calls `SetReply` from
inside the starting console's `TransferStarted`.

## Direct network play

<img src="../../public/screenshots/link-cable-menu.png" alt="Link cable menu: two games in this window, host, find games on this network, join, host port, network sync and network link (Fast when possible)" width="400">

1. One player chooses **Host network game** (on a phone: **Host over Wi-Fi**). The menu shows the
   host's addresses; the default port is 5738.
2. The other chooses **Find games on this network...** and picks the host (on a phone, the Link cable
   page searches as it opens), or **Join network game...** and types `192.168.1.5`, `name:port` or
   `[ipv6]:port`.
3. Allow AcidBoy through the firewall when asked. Over the internet the host must forward the port,
   or you can use [AcidBoy Online](online-client.md) instead, which needs no port forwarding.

Phones and computers can host and join each other in any mix.

A host keeps hosting when its guest leaves (unplugs or loses the connection): it waits again on the same port, so
the guest can rejoin without the host doing anything. **Disconnect** on the host stops hosting. Joining a phone that
hosts needs a direct route to it; a router that puts the phone and the computer on different subnets often lets the
phone reach the computer but not the other way round, so let the computer host then.

### LAN discovery (`Link/LinkDiscovery.cs`)

A host answers searches on UDP port 5739 until somebody joins. The protocol is separate from the link's, so it
never touches `ProtocolVersion`:

| Message | Bytes | Sent |
|---|---|---|
| Query | `"ACIDBOY?"`, `u8` version (1) | Broadcast by the searcher, twice, to 255.255.255.255 and each interface's broadcast address |
| Answer | `"ACIDBOY!"`, `u8` version, `u16` TCP port, the first 4 bytes of the ROM's SHA-1, `u8` length, UTF-8 title | Unicast back by each host still waiting |

Messages of another version are ignored. The searcher marks hosts that run the same ROM. Android holds a Wi-Fi
multicast lock while searching or hosting, since it filters broadcasts otherwise. On iOS, broadcasting needs an
entitlement Apple grants on request (`com.apple.developer.networking.multicast`); without it the search finds
nothing, and joining by address still works.

## Bluetooth (mobile)

Two phones link over Bluetooth LE with no network, Android and iPhone in any mix. The host is a GATT peripheral,
the joiner a central:

| Item | Value |
|---|---|
| Service | `a51db0e0-0001-4c1a-9e6b-2d3c4b5a6f70`, advertised |
| `rx` characteristic | `a51db0e0-0002-…`: the joiner writes to the host (write without response) |
| `tx` characteristic | `a51db0e0-0003-…`: the host notifies the joiner |
| Host's name | The game title, up to 20 bytes: manufacturer data (company 0xFFFF) from Android, the local name from iOS |

The bytes are the unchanged `NetworkLink` protocol. `PacketStream` turns them into packets of at most the
negotiated MTU minus 3 (Android asks for 247; iOS reports its own), with one packet in flight per direction:
Android waits for `onNotificationSent`/`onCharacteristicWrite`, iOS for `peripheralManagerIsReady` /
`peripheralIsReadyToSendWriteWithoutResponse`. Bluetooth always uses the loose (4-frame) sync, because its
round trips take a connection interval or two, like the internet's. GBA games link over Bluetooth only mirrored,
with the same game on both phones ([links that require mirroring](#links-that-require-mirroring)); the state takes a
few seconds to cross at Bluetooth speeds, shown as the start progress.

Permissions: Android 12+ asks for **Nearby devices** (scan, connect, advertise; never used for location);
Android 8-11 asks for location, which those versions need to scan. iOS asks for Bluetooth the first time.

On a phone, leaving the app pauses the game, and the partner sees "paused". iOS suspends apps in the background,
so after 20 s away the partner's link closes, the same as for Wi-Fi.

Fast forward is off while linked. Opening the menu or pausing freezes both games (the partner is
told why); the online chat does not pause anything. Reloading or resetting a game keeps a classic cable
plugged in, but the other game will usually lose track of the link, as on real hardware; it ends a mirrored link.

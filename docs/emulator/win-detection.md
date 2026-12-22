# Win detection (result trackers)

While two players are linked online, the emulator (desktop or phone) watches the game's memory and reports what
happens to the server. Reported results are:
- a round won, lost or drawn;
- a set or match;
- a trade.

Both emulators report independently, and a result only counts when **both reports are identical**
(*verified*). The server then decides the match and updates records and leaderboards; see
[Data model › Match outcomes](../server/data-model.md#match-outcomes).

## Supported games

| Game | Key | What is detected | Memory addresses from |
|---|---|---|---|
| Tetris | `tetris` | Each 2-player round (win, loss, draw) and the set: first to 5 wins | [kaspermeerts/tetris](https://github.com/kaspermeerts/tetris) |
| Dr. Mario | `dr-mario` | Each 2-player round and the match: first to 3 wins | [gbbolt/drmario-gbbolt](https://github.com/gbbolt/drmario-gbbolt) |
| Pokémon Red, Blue, Yellow (English) | `pokemon-gen1` | Link battle winners with both lead Pokémon; trades by name | [pret/pokered](https://github.com/pret/pokered), [pret/pokeyellow](https://github.com/pret/pokeyellow) |
| Pokémon Gold, Silver, Crystal (English) | `pokemon-gen2` | Link battle winners with both lead Pokémon; trades by name | [pret/pokegold](https://github.com/pret/pokegold), [pret/pokecrystal](https://github.com/pret/pokecrystal) |
| Pokémon Emerald (English) | `pokemon-gen3` | Link battle winners (single and double) with both lead Pokémon; trades by name | [pret/pokeemerald](https://github.com/pret/pokeemerald) |

Trackers are picked by the cartridge title (`GameResultTrackers.For` takes the loaded `IGameMedia`).
Other languages and revisions may keep their data elsewhere, and each tracker sanity-checks memory
so it stays silent rather than report nonsense; the Emerald tracker also checks the game code
(`BPEE`). Trackers read memory through `IMemoryInspector.Peek`, so they work for any console, and
they run on mirrored links too (Game Boy Advance games always play online that way), on this
player's own console.

## What gets reported

Payloads use a neutral **host/guest** point of view, so both emulators produce byte-identical JSON:

```json
{"game":"tetris","round":3,"winner":"host","score":{"host":2,"guest":1}}
```

| Kind | Meaning | Payload |
|---|---|---|
| `Battle` | One round or battle | `game`, `round`, `winner` (`host`/`guest`/`draw`), `score` (rounds won so far), optional `details` |
| `Set` | The end of a best-of series | Same shape; the final score |
| `Trade` | A finished Pokémon trade | `host` and `guest`: what each side gave (`species`, `name`, `level`, `otId`) |

Pokémon battles add `"details":{"host":{"lead":"Pikachu"},"guest":{"lead":"Squirtle"}}`.

## How each tracker works

### Tetris

Two-player state lives in high RAM:

| Address | Name | Meaning |
|---|---|---|
| `$FFE1` | `hGameState` | `$1B` game over → `$1D`/`$1E` init victory/defeat → `$20`/`$21` victory/defeat screen |
| `$FFD7` | `hOurWins` | Rounds won by this side |
| `$FFD8` | `hTheirWins` | Rounds won by the other side |

The init state's handler increments a counter, or neither for a draw (flag `$FFEF`), before the
result screen appears. The tracker:
1. remembers the counters when the round ends (`$1B`-`$1E`);
2. compares them when a result screen appears (`$20`/`$21`).

A counter reaching 5 ends the set.

### Dr. Mario

| Address | Name | Meaning |
|---|---|---|
| `$FFB1` | `hTwoPlayer` | Non-zero in a link game |
| `$FFE1` | `hGameState` | `$17` RoundEndSync → `$05` LevelCleared / `$0F` GameOver / `$06` RoundDraw → `$12` RoundOver |
| `$D000` | `wWins1` | Rounds won by this side |
| `$D001` | `wWins2` | Rounds won by the other side |

LevelCleared increments `wWins1`, GameOver increments `wWins2`, and a draw increments neither.
The counters are compared when `RoundOver` begins, and 3 wins end the match. Both counters reset
in `NextRound` after the results screen.

### Pokémon

`PokemonLayout` holds each game's addresses (link state, battle flag and result, party, traded
Pokémon, opponent's party). Battles end when the battle flag drops in the colosseum, and the result
byte says who won. A trade is detected when the party changes and its last member is the partner's
offered Pokémon. Species names come from `PokemonNames`, generated from pret's name tables: Gen 1
by internal index, Gen 2 by Pokédex number.

### Pokémon Emerald

`EmeraldRam` (in `PokemonGen3Tracker.cs`) holds the addresses, from pokeemerald's `pokeemerald.sym`
(its `symbols` branch):

| Address | Name | Meaning |
|---|---|---|
| `0x02022FEC` | `gBattleTypeFlags` | `BATTLE_TYPE_LINK` (bit 1) and `BATTLE_TYPE_LINK_IN_BATTLE` (bit 5) |
| `0x0202433A` | `gBattleOutcome` | 1 won, 2 lost, 3 drew, from this side (bit 7: someone ran) |
| `0x020244EC` | `gPlayerParty` | Six 100-byte `struct Pokemon` |
| `0x02024744` | `gEnemyParty` | The partner's party during a link battle or trade |
| `0x02032298` | `gSelectedTradeMonPositions` | This side's slot, then the partner's as 6-11; 255 after a trade |
| `0x03003124` | `gReceivedRemoteLinkPlayers` | Set while a link session is up |

- **Battles:** `BATTLE_TYPE_LINK_IN_BATTLE` is set once both parties are exchanged and cleared by
  `CB2_InitEndLinkBattle` while `gBattleOutcome` still holds the result, so its edges bracket a link
  battle. Multi, Frontier and recorded battles are ignored. The lead is each party's first Pokémon
  that isn't an egg and has HP left.
- **Trades:** `TradeMons` swaps the two chosen Pokémon in one go. While a link is up and both slots
  are chosen, the tracker fingerprints them (personality and OT ID) every frame and reports the trade
  the frame they trade places, before a trade evolution. In-game trades run with no link.
- **Party data is encrypted:** the 48 bytes at `0x20` are four substructures XORed with
  personality ^ OT ID and ordered by personality % 24 (`GetSubstruct`). `Gen3Mon` decrypts the
  species and checks the checksum at `0x1C`; the level (`0x54`) and HP (`0x56`) are plain. The OT ID
  reported is its public half.
- **Species** are numbered like the Pokédex up to Celebi (251); then come 25 unused slots, the Hoenn
  Pokémon in their own order (Treecko 277 to Chimecho 411) and 412 for an egg.

The Emerald addresses come from the disassembly and have been tested on memory written by the tests,
not yet in a real two-player game.

Tetris and Dr. Mario rest on the disassemblies and on tests that replay their state sequences.
Confirm a new tracker in real two-player play before relying on it.

## Adding a game

```mermaid
flowchart LR
    A["Find the state<br/>(disassembly, or F9 dumps<br/>+ --ram-diff)"] --> B["Write a tracker<br/>(AcidBoy.Online.Client/Games/)"] --> C["Register it<br/>(GameResultTrackers.For,<br/>GameKeys)"] --> D["Test by replaying<br/>memory states"] --> E["Confirm in real<br/>two-player play"]
```

1. **Find where the game keeps the result.** Prefer a public disassembly (search GitHub, Data
   Crystal, TCRF). Otherwise:
   - run a Debug build and press **F9** at two moments, e.g. mid-round and on the "you win" screen.
     Each press writes `ram-dumps/<title>-<time>.ram` next to `settings.json`;
   - run `acidboy --ram-diff a.ram b.ram` to list the bytes that changed (`C010: 01 -> 05`;
     banked WRAM shows as `D123/2`, HRAM as `FFxx`);
   - repeat with a loss and a draw until the counters and state values are clear.
2. **Write a tracker** in `src/AcidBoy.Online.Client/Games/`, which both apps use:
   - games with a win counter per side derive from `RoundCounterTracker` (see `TetrisTracker` and
     `DrMarioTracker`), which only needs the addresses and the state values;
   - anything else derives from `GameResultTracker` and calls `ReportRound`/`ReportSet` or `Enqueue`.
     The base class turns "I won" into host/guest.
   - read memory through `Read`/`Read16BigEndian` (`IMemoryInspector.Peek`), never through the normal bus, which has side effects.
3. **Register it:** add a key and display name to `GameKeys` (shared with the server), and a case to
   `GameResultTrackers.For` and `Supported`.
4. **Test it** like `VersusTrackerTests` (in `tests/AcidBoy.Tests/Client/`). Write the memory a round goes through on two consoles
   (host and guest) and assert identical payloads, the winner and the score, including draws and the
   end of a set.
5. **Play a real set** over AcidBoy Online and compare the emulator's history with the dashboard's match page.

### Candidate games

The admin dashboard's Overview lists the most-played linked games that still have no tracker, which
is the best guide. Well-known 2-player link games:

| Kind | Games |
|---|---|
| Puzzle | Tetris DX, Yoshi, Yoshi's Cookie, Kirby's Star Stacker, Tetris Attack, Pokémon Puzzle Challenge, Puyo Puyo (Pocket Puyo Puyo) |
| Sports | Tennis, Golf, Baseball, Mario Tennis, Mario Golf, F-1 Race |
| Battles | Pokémon Trading Card Game, Dragon Warrior Monsters 1 and 2 |
| Other | Wario Blast, Super Mario Bros. Deluxe (VS race) |

AcidBoy links two consoles; games for the 4-player adapter work in 2-player mode only.

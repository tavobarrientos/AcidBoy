using AcidBoy.Core;
using AcidBoy.GB.Cartridges;

namespace AcidBoy.Online.Games;

/// <summary>
/// Tetris (1989) 2-player games. Addresses from the kaspermeerts/tetris disassembly (hram.asm,
/// tetris.asm): <c>hGameState</c> $FFE1 goes $1B (end of game) → $1D/$1E (init victory/defeat,
/// which increments <c>hOurWins</c> $FFD7 or <c>hTheirWins</c> $FFD8 unless the round was a draw)
/// → $20/$21 (victory/defeat screen). A counter reaching 5 ends the set.
/// </summary>
internal sealed class TetrisTracker(bool isHost) : RoundCounterTracker(isHost, WinsPerSet)
{
    public const ushort GameState = 0xFFE1, OurWins = 0xFFD7, TheirWins = 0xFFD8;
    public const byte EndOfGame = 0x1B, InitVictory = 0x1D, InitDefeat = 0x1E, VictoryScreen = 0x20, DefeatScreen = 0x21;
    public const int WinsPerSet = 5;

    public static bool Recognizes(CartridgeHeader header) => header.Title == "TETRIS";

    public override string GameKey => GameKeys.Tetris;

    // Only the 2-player states use these counters; outside them the tracker just waits.
    protected override bool InVersusGame(IMemoryInspector memory) => true;
    protected override byte State(IMemoryInspector memory) => Read(memory, GameState);
    protected override (int Mine, int Theirs) Wins(IMemoryInspector memory) => (Read(memory, OurWins), Read(memory, TheirWins));
    protected override bool IsDeciding(byte state) => state is EndOfGame or InitVictory or InitDefeat;
    protected override bool IsRoundOver(byte state) => state is VictoryScreen or DefeatScreen;
}

/// <summary>
/// Dr. Mario 2-player (link) games. Addresses from the gbbolt/drmario-gbbolt disassembly (ram.inc,
/// bank_000.asm): with <c>hTwoPlayer</c> $FFB1 set, a round ends in <c>RoundEndSync</c> ($17),
/// then <c>LevelCleared</c> ($05) increments <c>wWins1</c> $D000 (this side), <c>GameOver</c> ($0F)
/// increments <c>wWins2</c> $D001 (the other side) or <c>RoundDraw</c> ($06) neither, and all go
/// to <c>RoundOver</c> ($12). A counter reaching 3 ends the match; both reset in <c>NextRound</c>.
/// </summary>
internal sealed class DrMarioTracker(bool isHost) : RoundCounterTracker(isHost, WinsPerSet)
{
    public const ushort TwoPlayer = 0xFFB1, GameState = 0xFFE1, Wins1 = 0xD000, Wins2 = 0xD001;
    public const byte RoundEndSync = 0x17, LevelCleared = 0x05, RoundDraw = 0x06, GameOver = 0x0F, RoundOver = 0x12;
    public const int WinsPerSet = 3;

    public static bool Recognizes(CartridgeHeader header) => header.Title is "DR.MARIO" or "DR. MARIO";

    public override string GameKey => GameKeys.DrMario;

    protected override bool InVersusGame(IMemoryInspector memory) => Read(memory, TwoPlayer) != 0;
    protected override byte State(IMemoryInspector memory) => Read(memory, GameState);
    protected override (int Mine, int Theirs) Wins(IMemoryInspector memory) => (Read(memory, Wins1), Read(memory, Wins2));
    protected override bool IsDeciding(byte state) => state is RoundEndSync or LevelCleared or RoundDraw or GameOver;
    protected override bool IsRoundOver(byte state) => state == RoundOver;
}

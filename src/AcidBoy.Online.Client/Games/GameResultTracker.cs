using System.Text.Json;
using System.Text.Json.Serialization;
using AcidBoy.Core;
using AcidBoy.GB.Cartridges;

namespace AcidBoy.Online.Games;

/// <summary>
/// Watches a linked game's memory for events worth recording in the match history: a finished
/// trade, a round or a whole set won in a PvP game. Both players' emulators report what they saw,
/// and the server marks a result verified when the two reports are identical. So payloads describe
/// events from a neutral "host"/"guest" point of view, never "me"/"them".
/// </summary>
internal interface IGameResultTracker
{
    /// <summary>The stable key results are filed under (see <see cref="GameKeys"/>).</summary>
    string GameKey { get; }

    /// <summary>Called after every emulated frame while linked online, with this player's console.</summary>
    void Update(IEmulator emulator);

    /// <summary>Returns the next observed event, if any.</summary>
    bool TryTake(out ResultKind kind, out string payload);
}

/// <summary>The games AcidBoy can detect results in.</summary>
internal static class GameResultTrackers
{
    public sealed record SupportedGame(string Key, string Titles, string Detects);

    public static readonly IReadOnlyList<SupportedGame> Supported =
    [
        new(GameKeys.Tetris, "Tetris", "Each round of a 2-player game and the set (first to 5 wins)"),
        new(GameKeys.DrMario, "Dr. Mario", "Each round of a 2-player game and the set (first to 3 wins)"),
        new(GameKeys.PokemonGen1, "Pokémon Red, Blue, Yellow (English)", "Link battle winners (with the leading Pokémon) and trades"),
        new(GameKeys.PokemonGen2, "Pokémon Gold, Silver, Crystal (English)", "Link battle winners (with the leading Pokémon) and trades"),
        new(GameKeys.PokemonGen3, "Pokémon Emerald (English)", "Link battle winners (with the leading Pokémon) and trades"),
    ];

    /// <summary>A tracker for the loaded game, or null if it has none.</summary>
    public static IGameResultTracker? For(IGameMedia media, bool isHost) => media switch
    {
        Cartridge cartridge => For(cartridge.Header, isHost),
        _ when PokemonGen3Tracker.Recognizes(media) => new PokemonGen3Tracker(isHost),
        _ => null,
    };

    /// <summary>A tracker for a Game Boy game, picked by its header title.</summary>
    internal static IGameResultTracker? For(CartridgeHeader header, bool isHost) =>
        PokemonLayout.For(header) is { } layout ? new PokemonTracker(layout, isHost)
        : TetrisTracker.Recognizes(header) ? new TetrisTracker(isHost)
        : DrMarioTracker.Recognizes(header) ? new DrMarioTracker(isHost)
        : null;
}

/// <summary>
/// Shared plumbing for trackers: memory reads, a queue of results, and building PvP payloads from
/// this console's point of view ("I won") into the shared host/guest one.
/// </summary>
internal abstract class GameResultTracker(bool isHost) : IGameResultTracker
{
    protected static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Queue<(ResultKind, string)> _results = new();

    public abstract string GameKey { get; }
    protected bool IsHost { get; } = isHost;

    /// <summary>Rounds reported so far in the current set (or match, for games without sets).</summary>
    protected int Round { get; set; }

    /// <summary>Trackers read memory only; a console that can't be read is ignored.</summary>
    public void Update(IEmulator emulator)
    {
        if (emulator is IMemoryInspector memory) Update(memory);
    }

    protected abstract void Update(IMemoryInspector memory);

    public bool TryTake(out ResultKind kind, out string payload)
    {
        if (_results.TryDequeue(out var result))
        {
            (kind, payload) = result;
            return true;
        }
        kind = default;
        payload = "";
        return false;
    }

    protected void Enqueue(ResultKind kind, object payload) => _results.Enqueue((kind, JsonSerializer.Serialize(payload, Json)));

    /// <summary>Who won, as host/guest. <paramref name="iWon"/> null is a draw.</summary>
    protected string Winner(bool? iWon) => iWon switch
    {
        null => PvpPayload.Draw,
        true => IsHost ? PvpPayload.Host : PvpPayload.Guest,
        false => IsHost ? PvpPayload.Guest : PvpPayload.Host,
    };

    protected Score ToScore(int mine, int theirs) => IsHost ? new Score(mine, theirs) : new Score(theirs, mine);

    /// <summary>Picks this side's and the other side's values into host/guest order.</summary>
    protected (T Host, T Guest) Sides<T>(T mine, T theirs) => IsHost ? (mine, theirs) : (theirs, mine);

    protected void ReportRound(bool? iWon, int myScore, int theirScore, object? details = null)
    {
        Round++;
        Enqueue(ResultKind.Battle, new PvpReport(GameKey, Round, Winner(iWon), ToScore(myScore, theirScore), details));
    }

    protected void ReportSet(bool? iWon, int myScore, int theirScore)
    {
        Enqueue(ResultKind.Set, new PvpReport(GameKey, Round, Winner(iWon), ToScore(myScore, theirScore), null));
        Round = 0;
    }

    protected static byte Read(IMemoryInspector memory, uint address) => memory.Peek(address);

    /// <summary>Game Boy games of this era store 16-bit IDs big-endian.</summary>
    protected static int Read16BigEndian(IMemoryInspector memory, uint address) => Read(memory, address) << 8 | Read(memory, address + 1);
}

/// <summary>The common Battle/Set payload; property order is fixed so both players serialize identically.</summary>
internal sealed record PvpReport(string Game, int Round, string Winner, Score? Score, object? Details);

internal sealed record Score(int Host, int Guest);

/// <summary>
/// For games that keep a round-win counter per side: a round ends when the game enters its
/// "round over" state. Whichever counter went up since the round's last moment of play decides
/// the round (neither: a draw), and a counter reaching <c>winsPerSet</c> ends the set.
/// </summary>
internal abstract class RoundCounterTracker(bool isHost, int winsPerSet) : GameResultTracker(isHost)
{
    private byte _lastState = 0xFF;
    private (int Mine, int Theirs)? _before;

    /// <summary>True while a 2-player game is running (counters mean something).</summary>
    protected abstract bool InVersusGame(IMemoryInspector memory);
    protected abstract byte State(IMemoryInspector memory);
    protected abstract (int Mine, int Theirs) Wins(IMemoryInspector memory);
    /// <summary>States in which the round's result is settled but not yet counted.</summary>
    protected abstract bool IsDeciding(byte state);
    /// <summary>States that show the counted result.</summary>
    protected abstract bool IsRoundOver(byte state);

    protected override void Update(IMemoryInspector memory)
    {
        if (!InVersusGame(memory))
        {
            _before = null;
            _lastState = 0xFF;
            return;
        }
        var (mine, theirs) = Wins(memory);
        if (mine > winsPerSet || theirs > winsPerSet) return; // not a counter: memory looks wrong this frame
        byte state = State(memory);

        if (IsDeciding(state) && !IsDeciding(_lastState)) _before = (mine, theirs);
        if (IsRoundOver(state) && !IsRoundOver(_lastState) && _before is { } before)
        {
            bool? iWon = mine > before.Mine ? true : theirs > before.Theirs ? false : null;
            ReportRound(iWon, mine, theirs);
            if (mine >= winsPerSet || theirs >= winsPerSet) ReportSet(mine >= winsPerSet, mine, theirs);
            _before = null;
        }
        _lastState = state;
    }
}

using AcidBoy.Core;
using AcidBoy.GB.Cartridges;

namespace AcidBoy.Online.Games;

/// <summary>Where a Pokémon game keeps the link and party state (addresses from pret's disassemblies).</summary>
internal sealed record PokemonLayout(
    string Name,
    int Generation,
    ushort LinkState, byte Trading, byte Battling,
    ushort InBattle, ushort BattleResult,
    ushort PartyCount, ushort PartySpecies, ushort PartyMons, int MonSize, int OtIdOffset, int LevelOffset,
    ushort TradedPlayerSpecies, ushort TradedEnemySpecies, ushort TradedPlayerOtId, ushort TradedEnemyOtId,
    ushort EnemyPartySpecies)
{
    private const byte LinkStateTrading = 0x32, LinkStateBattling = 0x04; // Gen 1 wLinkState
    private const byte LinkTradeCenter = 2, LinkColosseum = 3;             // Gen 2 wLinkMode

    public static readonly PokemonLayout RedBlue = new("Red/Blue", 1,
        0xD12B, LinkStateTrading, LinkStateBattling, 0xD057, 0xCF0B,
        0xD163, 0xD164, 0xD16B, 44, 12, 33,
        0xCD3D, 0xCD3E, 0xCD4C, 0xCD59,
        0xD89D); // wEnemyPartySpecies: the link partner's party in a link battle

    public static readonly PokemonLayout Yellow = new("Yellow", 1,
        0xD12A, LinkStateTrading, LinkStateBattling, 0xD056, 0xCF0B,
        0xD162, 0xD163, 0xD16A, 44, 12, 33,
        0xCD3D, 0xCD3E, 0xCD4C, 0xCD59,
        0xD89C);

    public static readonly PokemonLayout GoldSilver = new("Gold/Silver", 2,
        0xD042, LinkTradeCenter, LinkColosseum, 0xD116, 0xCFE9,
        0xDA22, 0xDA23, 0xDA2A, 48, 6, 31,
        0xC5D0, 0xC601, 0xC5FF, 0xC630,
        0xDD56); // wOTPartySpecies

    public static readonly PokemonLayout Crystal = new("Crystal", 2,
        0xC2DC, LinkTradeCenter, LinkColosseum, 0xD22D, 0xD0EE,
        0xDCD7, 0xDCD8, 0xDCDF, 48, 6, 31,
        0xC6D0, 0xC702, 0xC6FF, 0xC731,
        0xD281);

    public string GameKey => Generation == 1 ? GameKeys.PokemonGen1 : GameKeys.PokemonGen2;

    /// <summary>
    /// Matches by header title. Only the English releases share these addresses; other languages
    /// fail <see cref="PokemonTracker"/>'s sanity checks and are then ignored.
    /// </summary>
    public static PokemonLayout? For(CartridgeHeader header) => header.Title switch
    {
        "POKEMON RED" or "POKEMON BLUE" => RedBlue,
        "POKEMON YELLOW" => Yellow,
        "POKEMON_GLD" or "POKEMON_SLV" => GoldSilver,
        "PM_CRYSTAL" => Crystal,
        _ => null,
    };
}

/// <summary>Trade payload: what each side gave. Property order is fixed so both players serialize identically.</summary>
internal sealed record TradedMon(int Species, string Name, int Level, int OtId);
internal sealed record TradePayload(TradedMon Host, TradedMon Guest);

/// <summary>Battle details: each side's leading Pokémon.</summary>
internal sealed record BattleLeads(LeadMon Host, LeadMon Guest);
internal sealed record LeadMon(string Lead);

/// <summary>
/// Detects finished link trades and link battles in Pokémon Gen 1 and 2.
/// <para>
/// <b>Trades:</b> while in the trade center, the party is fingerprinted every frame. A trade has
/// completed when the party changes and its last member is the partner's offered Pokémon (the games
/// append the received Pokémon at the end), matching species and OT ID.
/// </para>
/// <para>
/// <b>Battles:</b> in the colosseum, the battle flag dropping to zero ends a battle; the result byte
/// says who won. Each battle is a round; the score counts battles won in this match. The leading
/// Pokémon of both parties are read when the battle starts.
/// </para>
/// </summary>
internal sealed class PokemonTracker(PokemonLayout layout, bool isHost) : GameResultTracker(isHost)
{
    private Party? _party;
    private bool _wasInBattle;
    private bool _disabled;
    private BattleLeads? _leads;
    private int _myWins, _theirWins;

    private sealed record Party(int[] Species, int[] Levels, int[] OtIds)
    {
        public bool SameAs(Party other) => Species.AsSpan().SequenceEqual(other.Species) && OtIds.AsSpan().SequenceEqual(other.OtIds);
    }

    public PokemonLayout Layout => layout;
    public override string GameKey => layout.GameKey;

    private string Name(int species) => PokemonNames.Name(layout.Generation, species);

    protected override void Update(IMemoryInspector memory)
    {
        if (_disabled) return;
        byte state = Read(memory, layout.LinkState);

        if (state == layout.Trading)
        {
            var party = ReadParty(memory);
            if (party is null)
            {
                _disabled = true; // not the layout we expected (another language or revision)
                return;
            }
            if (_party is not null && !party.SameAs(_party)) CheckTrade(memory, _party, party);
            _party = party;
        }
        else
        {
            _party = null;
        }

        bool inBattle = state == layout.Battling && Read(memory, layout.InBattle) != 0;
        if (inBattle && !_wasInBattle)
        {
            var (host, guest) = Sides(Name(Read(memory, layout.PartySpecies)), Name(Read(memory, layout.EnemyPartySpecies)));
            _leads = new BattleLeads(new LeadMon(host), new LeadMon(guest));
        }
        if (_wasInBattle && !inBattle && state == layout.Battling)
        {
            int result = Read(memory, layout.BattleResult) & 0x3F; // Gen 2 keeps flags in bits 6-7
            bool? iWon = result switch { 0 => true, 1 => false, _ => null };
            if (result <= 2)
            {
                if (iWon == true) _myWins++;
                else if (iWon == false) _theirWins++;
                ReportRound(iWon, _myWins, _theirWins, _leads);
            }
            _leads = null;
        }
        _wasInBattle = inBattle;
    }

    private void CheckTrade(IMemoryInspector memory, Party before, Party after)
    {
        if (after.Species.Length != before.Species.Length) return; // one out, one in: the count stays the same
        int receivedSpecies = Read(memory, layout.TradedEnemySpecies);
        int receivedOtId = Read16BigEndian(memory, layout.TradedEnemyOtId);
        int last = after.Species.Length - 1;
        if (last < 0 || after.Species[last] != receivedSpecies || after.OtIds[last] != receivedOtId) return;

        int sentSpecies = Read(memory, layout.TradedPlayerSpecies);
        int sentOtId = Read16BigEndian(memory, layout.TradedPlayerOtId);
        int sentIndex = Enumerable.Range(0, before.Species.Length)
            .FirstOrDefault(i => before.Species[i] == sentSpecies && before.OtIds[i] == sentOtId, -1);
        if (sentIndex < 0) return;

        var sent = new TradedMon(sentSpecies, Name(sentSpecies), before.Levels[sentIndex], sentOtId);
        var received = new TradedMon(receivedSpecies, Name(receivedSpecies), after.Levels[last], receivedOtId);
        var (host, guest) = Sides(sent, received);
        Enqueue(ResultKind.Trade, new TradePayload(host, guest));
    }

    /// <summary>Reads the party, or null if the memory does not look like a party list.</summary>
    private Party? ReadParty(IMemoryInspector memory)
    {
        int count = Read(memory, layout.PartyCount);
        if (count > 6) return null;
        if (Read(memory, (ushort)(layout.PartySpecies + count)) != 0xFF) return null; // the species list ends with $FF
        var species = new int[count];
        var levels = new int[count];
        var otIds = new int[count];
        for (int i = 0; i < count; i++)
        {
            ushort mon = (ushort)(layout.PartyMons + i * layout.MonSize);
            species[i] = Read(memory, mon);
            if (species[i] != Read(memory, (ushort)(layout.PartySpecies + i))) return null; // mid-update; try next frame
            levels[i] = Read(memory, (ushort)(mon + layout.LevelOffset));
            otIds[i] = Read16BigEndian(memory, (ushort)(mon + layout.OtIdOffset));
        }
        return new Party(species, levels, otIds);
    }
}

using System.Text.Json;
using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Online;

namespace AcidBoy.Desktop.Online;

/// <summary>
/// Watches a linked game's memory for events worth recording in the match history (a finished trade,
/// a link battle's winner). Both players' emulators report what they saw; the server marks a result
/// verified when the two reports are identical, so payloads describe the event from a neutral
/// "host"/"guest" point of view rather than "me"/"them".
/// </summary>
internal interface IGameResultTracker
{
    /// <summary>Called after every emulated frame while linked online.</summary>
    void Update(GameBoy gb);

    /// <summary>Returns the next observed event, if any.</summary>
    bool TryTake(out ResultKind kind, out string payload);
}

internal static class GameResultTrackers
{
    /// <summary>A tracker for the loaded game, or null if it has none (only English Pokémon releases so far).</summary>
    public static IGameResultTracker? For(CartridgeHeader header, bool isHost) =>
        PokemonLayout.For(header) is { } layout ? new PokemonTracker(layout, isHost) : null;
}

/// <summary>Where a Pokémon game keeps the link and party state (addresses from pret's disassemblies).</summary>
internal sealed record PokemonLayout(
    string Name,
    int Generation,
    ushort LinkState, byte Trading, byte Battling,
    ushort InBattle, ushort BattleResult,
    ushort PartyCount, ushort PartySpecies, ushort PartyMons, int MonSize, int OtIdOffset, int LevelOffset,
    ushort TradedPlayerSpecies, ushort TradedEnemySpecies, ushort TradedPlayerOtId, ushort TradedEnemyOtId)
{
    private const byte LinkStateTrading = 0x32, LinkStateBattling = 0x04; // Gen 1 wLinkState
    private const byte LinkTradeCenter = 2, LinkColosseum = 3;             // Gen 2 wLinkMode

    public static readonly PokemonLayout RedBlue = new("Red/Blue", 1,
        0xD12B, LinkStateTrading, LinkStateBattling, 0xD057, 0xCF0B,
        0xD163, 0xD164, 0xD16B, 44, 12, 33,
        0xCD3D, 0xCD3E, 0xCD4C, 0xCD59);

    public static readonly PokemonLayout Yellow = new("Yellow", 1,
        0xD12A, LinkStateTrading, LinkStateBattling, 0xD056, 0xCF0B,
        0xD162, 0xD163, 0xD16A, 44, 12, 33,
        0xCD3D, 0xCD3E, 0xCD4C, 0xCD59);

    public static readonly PokemonLayout GoldSilver = new("Gold/Silver", 2,
        0xD042, LinkTradeCenter, LinkColosseum, 0xD116, 0xCFE9,
        0xDA22, 0xDA23, 0xDA2A, 48, 6, 31,
        0xC5D0, 0xC601, 0xC5FF, 0xC630);

    public static readonly PokemonLayout Crystal = new("Crystal", 2,
        0xC2DC, LinkTradeCenter, LinkColosseum, 0xD22D, 0xD0EE,
        0xDCD7, 0xDCD8, 0xDCDF, 48, 6, 31,
        0xC6D0, 0xC702, 0xC6FF, 0xC731);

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

/// <summary>Trade and battle payloads; property order is fixed so both players serialize identically.</summary>
internal sealed record TradedMon(int Species, int Level, int OtId);
internal sealed record TradePayload(TradedMon Host, TradedMon Guest);
internal sealed record BattlePayload(string Winner);

/// <summary>
/// Detects finished link trades and link battles in Pokémon Gen 1 and 2.
/// <para>
/// <b>Trades:</b> while in the trade center, the party is fingerprinted every frame. A trade has
/// completed when the party changes and its last member is the partner's offered Pokémon (the games
/// append the received Pokémon at the end), matching species and OT ID.
/// </para>
/// <para><b>Battles:</b> in the colosseum, the battle flag dropping to zero ends a battle; the result byte says who won.</para>
/// </summary>
internal sealed class PokemonTracker(PokemonLayout layout, bool isHost) : IGameResultTracker
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Queue<(ResultKind, string)> _results = new();
    private Party? _party;
    private bool _wasInBattle;
    private bool _disabled;

    private sealed record Party(int[] Species, int[] Levels, int[] OtIds)
    {
        public bool SameAs(Party other) => Species.AsSpan().SequenceEqual(other.Species) && OtIds.AsSpan().SequenceEqual(other.OtIds);
    }

    public PokemonLayout Layout => layout;

    public void Update(GameBoy gb)
    {
        if (_disabled) return;
        byte state = Read(gb, layout.LinkState);

        if (state == layout.Trading)
        {
            var party = ReadParty(gb);
            if (party is null)
            {
                _disabled = true; // not the layout we expected (another language or revision)
                return;
            }
            if (_party is not null && !party.SameAs(_party)) CheckTrade(gb, _party, party);
            _party = party;
        }
        else
        {
            _party = null;
        }

        bool inBattle = state == layout.Battling && Read(gb, layout.InBattle) != 0;
        if (_wasInBattle && !inBattle && state == layout.Battling)
        {
            int result = Read(gb, layout.BattleResult) & 0x3F; // Gen 2 keeps flags in bits 6-7
            string? winner = result switch
            {
                0 => isHost ? "host" : "guest",
                1 => isHost ? "guest" : "host",
                2 => "draw",
                _ => null,
            };
            if (winner is not null)
                _results.Enqueue((ResultKind.Battle, JsonSerializer.Serialize(new BattlePayload(winner), Json)));
        }
        _wasInBattle = inBattle;
    }

    private void CheckTrade(GameBoy gb, Party before, Party after)
    {
        if (after.Species.Length != before.Species.Length) return; // one out, one in: the count stays the same
        int receivedSpecies = Read(gb, layout.TradedEnemySpecies);
        int receivedOtId = Read16(gb, layout.TradedEnemyOtId);
        int last = after.Species.Length - 1;
        if (last < 0 || after.Species[last] != receivedSpecies || after.OtIds[last] != receivedOtId) return;

        int sentSpecies = Read(gb, layout.TradedPlayerSpecies);
        int sentOtId = Read16(gb, layout.TradedPlayerOtId);
        int sentIndex = Enumerable.Range(0, before.Species.Length)
            .FirstOrDefault(i => before.Species[i] == sentSpecies && before.OtIds[i] == sentOtId, -1);
        if (sentIndex < 0) return;

        var sent = new TradedMon(sentSpecies, before.Levels[sentIndex], sentOtId);
        var received = new TradedMon(receivedSpecies, after.Levels[last], receivedOtId);
        var payload = isHost ? new TradePayload(sent, received) : new TradePayload(received, sent);
        _results.Enqueue((ResultKind.Trade, JsonSerializer.Serialize(payload, Json)));
    }

    /// <summary>Reads the party, or null if the memory does not look like a party list.</summary>
    private Party? ReadParty(GameBoy gb)
    {
        int count = Read(gb, layout.PartyCount);
        if (count > 6) return null;
        if (Read(gb, (ushort)(layout.PartySpecies + count)) != 0xFF) return null; // the species list ends with $FF
        var species = new int[count];
        var levels = new int[count];
        var otIds = new int[count];
        for (int i = 0; i < count; i++)
        {
            ushort mon = (ushort)(layout.PartyMons + i * layout.MonSize);
            species[i] = Read(gb, mon);
            if (species[i] != Read(gb, (ushort)(layout.PartySpecies + i))) return null; // mid-update; try next frame
            levels[i] = Read(gb, (ushort)(mon + layout.LevelOffset));
            otIds[i] = Read16(gb, (ushort)(mon + layout.OtIdOffset));
        }
        return new Party(species, levels, otIds);
    }

    private static byte Read(GameBoy gb, ushort address) => gb.Bus.PeekWram(address, bank: 1);

    /// <summary>Pokémon games store 16-bit IDs big-endian.</summary>
    private static int Read16(GameBoy gb, ushort address) => Read(gb, address) << 8 | Read(gb, (ushort)(address + 1));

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
}

/// <summary>Turns stored result payloads into short descriptions for the history screen.</summary>
internal static class MatchResults
{
    public static string Describe(MatchResultDto result, MatchSummaryDto match)
    {
        string me = match.WasHost ? "host" : "guest", them = match.WasHost ? "guest" : "host";
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(result.Payload);
            return result.Kind switch
            {
                ResultKind.Trade => $"Trade: gave {Mon(json, me)}, got {Mon(json, them)}",
                ResultKind.Battle => json.GetProperty("winner").GetString() switch
                {
                    "draw" => "Battle: draw",
                    var winner when winner == me => "Battle: you won",
                    _ => "Battle: you lost",
                },
                _ => result.Kind.ToString(),
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return result.Kind.ToString();
        }
    }

    private static string Mon(JsonElement json, string side)
    {
        var mon = json.GetProperty(side);
        return $"#{mon.GetProperty("species").GetInt32()} (Lv {mon.GetProperty("level").GetInt32()})";
    }
}

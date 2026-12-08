using System.Text.Json;
using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Online;
using AcidBoy.Online.Games;
using AcidBoy.Tests.Core;

namespace AcidBoy.Tests.Client;

public class PokemonTrackerTests
{
    private static GameBoy Console() => LinkTests.Create([0x18, 0xFE]);

    private static void WriteParty(GameBoy gb, PokemonLayout layout, params (int Species, int Level, int OtId)[] party)
    {
        gb.Bus.Write(layout.PartyCount, (byte)party.Length);
        for (int i = 0; i < party.Length; i++)
        {
            var (species, level, otId) = party[i];
            gb.Bus.Write((ushort)(layout.PartySpecies + i), (byte)species);
            ushort mon = (ushort)(layout.PartyMons + i * layout.MonSize);
            gb.Bus.Write(mon, (byte)species);
            gb.Bus.Write((ushort)(mon + layout.LevelOffset), (byte)level);
            gb.Bus.Write((ushort)(mon + layout.OtIdOffset), (byte)(otId >> 8));
            gb.Bus.Write((ushort)(mon + layout.OtIdOffset + 1), (byte)otId);
        }
        gb.Bus.Write((ushort)(layout.PartySpecies + party.Length), 0xFF);
    }

    private static void SetTraded(GameBoy gb, PokemonLayout layout, int sentSpecies, int sentOtId, int gotSpecies, int gotOtId)
    {
        gb.Bus.Write(layout.TradedPlayerSpecies, (byte)sentSpecies);
        gb.Bus.Write(layout.TradedEnemySpecies, (byte)gotSpecies);
        gb.Bus.Write(layout.TradedPlayerOtId, (byte)(sentOtId >> 8));
        gb.Bus.Write((ushort)(layout.TradedPlayerOtId + 1), (byte)sentOtId);
        gb.Bus.Write(layout.TradedEnemyOtId, (byte)(gotOtId >> 8));
        gb.Bus.Write((ushort)(layout.TradedEnemyOtId + 1), (byte)gotOtId);
    }

    public static TheoryData<string> Layouts => new() { "RedBlue", "Yellow", "GoldSilver", "Crystal" };

    private static PokemonLayout Layout(string name) => name switch
    {
        "RedBlue" => PokemonLayout.RedBlue,
        "Yellow" => PokemonLayout.Yellow,
        "GoldSilver" => PokemonLayout.GoldSilver,
        _ => PokemonLayout.Crystal,
    };

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Both_Players_Report_The_Same_Trade(string name)
    {
        var layout = Layout(name);
        string Observe(bool host, (int, int, int)[] before, (int, int, int)[] after, int sent, int sentOt, int got, int gotOt)
        {
            var gb = Console();
            var tracker = new PokemonTracker(layout, host);
            gb.Bus.Write(layout.LinkState, layout.Trading);
            WriteParty(gb, layout, before);
            tracker.Update(gb);
            Assert.False(tracker.TryTake(out _, out _));

            SetTraded(gb, layout, sent, sentOt, got, gotOt);
            WriteParty(gb, layout, after);
            tracker.Update(gb);
            Assert.True(tracker.TryTake(out var kind, out string payload));
            Assert.Equal(ResultKind.Trade, kind);
            return payload;
        }

        // The host trades its Pikachu (25, Lv 12, OT 1111) for the guest's Squirtle (7, Lv 9, OT 2222).
        string hostView = Observe(true, [(1, 5, 1111), (25, 12, 1111)], [(1, 5, 1111), (7, 9, 2222)], 25, 1111, 7, 2222);
        string guestView = Observe(false, [(7, 9, 2222), (16, 3, 2222)], [(16, 3, 2222), (25, 12, 1111)], 7, 2222, 25, 1111);
        Assert.Equal(hostView, guestView);

        var json = JsonSerializer.Deserialize<JsonElement>(hostView);
        Assert.Equal(25, json.GetProperty("host").GetProperty("species").GetInt32());
        Assert.Equal(12, json.GetProperty("host").GetProperty("level").GetInt32());
        Assert.Equal(7, json.GetProperty("guest").GetProperty("species").GetInt32());
    }

    [Fact]
    public void A_Party_Change_Outside_A_Trade_Is_Ignored()
    {
        var layout = PokemonLayout.RedBlue;
        var gb = Console();
        var tracker = new PokemonTracker(layout, isHost: true);
        gb.Bus.Write(layout.LinkState, layout.Trading);
        WriteParty(gb, layout, (1, 5, 1111), (4, 5, 1111));
        tracker.Update(gb);
        WriteParty(gb, layout, (4, 5, 1111), (1, 5, 1111)); // reordered, no trade data
        tracker.Update(gb);
        Assert.False(tracker.TryTake(out _, out _));
    }

    [Theory]
    [InlineData(true, 0, "host")]
    [InlineData(true, 1, "guest")]
    [InlineData(false, 0, "guest")]
    [InlineData(false, 1, "host")]
    [InlineData(false, 0x80 | 2, "draw")] // Gen 2 flag bits are ignored
    public void Battle_Winners_Are_Named_From_The_Hosts_Side(bool host, int result, string winner)
    {
        var layout = PokemonLayout.Crystal;
        var gb = Console();
        var tracker = new PokemonTracker(layout, host);
        gb.Bus.Write(layout.LinkState, layout.Battling);
        gb.Bus.Write(layout.InBattle, 2);
        tracker.Update(gb);
        gb.Bus.Write(layout.BattleResult, (byte)result);
        gb.Bus.Write(layout.InBattle, 0);
        tracker.Update(gb);
        Assert.True(tracker.TryTake(out var kind, out string payload));
        Assert.Equal(ResultKind.Battle, kind);
        Assert.Equal(winner, JsonSerializer.Deserialize<JsonElement>(payload).GetProperty("winner").GetString());
    }

    [Fact]
    public void Garbage_Memory_Disables_The_Tracker()
    {
        var layout = PokemonLayout.RedBlue;
        var gb = Console();
        var tracker = new PokemonTracker(layout, isHost: true);
        gb.Bus.Write(layout.LinkState, layout.Trading);
        gb.Bus.Write(layout.PartyCount, 40); // impossible
        tracker.Update(gb);
        WriteParty(gb, layout, (1, 5, 1));
        tracker.Update(gb);
        WriteParty(gb, layout, (2, 5, 1));
        SetTraded(gb, layout, 1, 1, 2, 1);
        tracker.Update(gb);
        Assert.False(tracker.TryTake(out _, out _));
    }

    [Theory]
    [InlineData("POKEMON RED", "Red/Blue")]
    [InlineData("POKEMON YELLOW", "Yellow")]
    [InlineData("POKEMON_SLV", "Gold/Silver")]
    [InlineData("PM_CRYSTAL", "Crystal")]
    [InlineData("TETRIS", null)]
    public void Games_Are_Recognized_By_Title(string title, string? layout)
    {
        var header = new CartridgeHeader
        {
            Title = title, CgbFlag = 0, CartridgeType = 0, RomSize = 0x8000, RamSize = 0,
            HeaderChecksum = 0, SgbFlag = 0, OldLicensee = 0, HeaderChecksumValid = true,
        };
        Assert.Equal(layout, PokemonLayout.For(header)?.Name);
    }

    [Fact]
    public void History_Describes_Results_From_The_Players_Side()
    {
        var match = new MatchSummaryDto(Guid.NewGuid(), new AccountDto(Guid.NewGuid(), "Gary", null), WasHost: false,
            "POKEMON BLUE", "POKEMON RED", DateTimeOffset.UtcNow, null, null, []);
        var trade = new MatchResultDto(0, ResultKind.Trade,
            """{"host":{"species":25,"level":12,"otId":1},"guest":{"species":7,"level":9,"otId":2}}""", true);
        Assert.Equal("Trade: gave #7 (Lv 9), got #25 (Lv 12)", MatchResults.Describe(trade, match));
        Assert.Equal("Battle: you won", MatchResults.Describe(new MatchResultDto(1, ResultKind.Battle, """{"winner":"guest"}""", true), match));
    }
}

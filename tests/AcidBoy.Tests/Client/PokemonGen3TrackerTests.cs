using System.Buffers.Binary;
using System.Text.Json;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.Online;
using AcidBoy.Online.Games;
using AcidBoy.Tests.GBA;

namespace AcidBoy.Tests.Client;

public class PokemonGen3TrackerTests
{
    /// <summary>A Pokémon to put in memory; personality % 24 picks where its species goes.</summary>
    internal sealed record Mon(int Species, int Level, uint Personality, uint OtId, int Hp = 20, bool Egg = false);

    internal static GameBoyAdvance Console(string gameCode = "BPEE")
    {
        byte[] rom = GbaTestRoms.Create([GbaTestRoms.ArmBranchToSelf], title: "POKEMON EMER");
        System.Text.Encoding.ASCII.GetBytes(gameCode, rom.AsSpan(0xAC, 4));
        rom[0xBD] = GbaCartridge.HeaderComplement(rom);
        return new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
    }

    private static Span<byte> Ram(GameBoyAdvance gba, uint address, int length) =>
        address >= 0x03000000 ? gba.Bus.Iwram.AsSpan((int)(address - 0x03000000), length) : gba.Bus.Ewram.AsSpan((int)(address - 0x02000000), length);

    /// <summary>Writes a party <c>struct Pokemon</c> the way the game stores it: checksummed, then encrypted.</summary>
    internal static void WriteMon(GameBoyAdvance gba, uint address, Mon mon)
    {
        ReadOnlySpan<int> growthSlot = [0, 0, 0, 0, 0, 0, 1, 1, 2, 3, 2, 3, 1, 1, 2, 3, 2, 3, 1, 1, 2, 3, 2, 3];
        var bytes = new byte[Gen3Mon.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, mon.Personality);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), mon.OtId);
        bytes[0x13] = (byte)(1 << 1 | (mon.Egg ? 1 << 2 : 0)); // hasSpecies, isEgg
        var secure = bytes.AsSpan(0x20, 48);
        int growth = growthSlot[(int)(mon.Personality % 24)] * 12;
        BinaryPrimitives.WriteUInt16LittleEndian(secure[growth..], (ushort)mon.Species);
        BinaryPrimitives.WriteUInt32LittleEndian(secure[(growth + 4)..], 1234); // experience, so the checksum sees more than the species
        secure[(growth + 12) % 48] = 0x5A; // a byte of another substructure
        ushort sum = 0;
        for (int i = 0; i < 48; i += 2) sum += BinaryPrimitives.ReadUInt16LittleEndian(secure[i..]);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x1C), sum);
        uint key = mon.Personality ^ mon.OtId;
        for (int i = 0; i < 48; i += 4)
            BinaryPrimitives.WriteUInt32LittleEndian(secure[i..], BinaryPrimitives.ReadUInt32LittleEndian(secure[i..]) ^ key);
        bytes[0x54] = (byte)mon.Level;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x56), (ushort)mon.Hp);
        bytes.CopyTo(Ram(gba, address, Gen3Mon.Size));
    }

    internal static void WriteParty(GameBoyAdvance gba, uint party, params Mon[] mons)
    {
        Ram(gba, party, Gen3Mon.Size * EmeraldRam.PartySize).Clear();
        for (int i = 0; i < mons.Length; i++) WriteMon(gba, party + (uint)(i * Gen3Mon.Size), mons[i]);
    }

    private static void SetBattleFlags(GameBoyAdvance gba, uint flags) =>
        BinaryPrimitives.WriteUInt32LittleEndian(Ram(gba, EmeraldRam.BattleTypeFlags, 4), flags);

    private static void SetOutcome(GameBoyAdvance gba, byte outcome) => Ram(gba, EmeraldRam.BattleOutcome, 1)[0] = outcome;

    // The host leads with Mudkip (an egg and a fainted Pokémon come first); the guest with Rayquaza.
    private static readonly Mon[] HostParty =
        [new(280, 5, 0x1234_5617, 0x0000_1111, Egg: true), new(25, 12, 0xABCD_0007, 0x0000_1111, Hp: 0), new(283, 14, 0x0000_0012, 0x0000_1111)];
    private static readonly Mon[] GuestParty = [new(406, 70, 0xDEAD_BEEF, 0x8765_2222), new(1, 5, 0x0000_0017, 0x8765_2222)];

    private static string? Battle(bool host, byte outcome, uint flags = EmeraldRam.Link)
    {
        var gba = Console();
        var tracker = new PokemonGen3Tracker(host);
        WriteParty(gba, EmeraldRam.PlayerParty, host ? HostParty : GuestParty);
        WriteParty(gba, EmeraldRam.EnemyParty, host ? GuestParty : HostParty);
        SetBattleFlags(gba, flags);
        tracker.Update(gba);
        SetBattleFlags(gba, flags | EmeraldRam.LinkInBattle);
        tracker.Update(gba);
        SetOutcome(gba, outcome);
        tracker.Update(gba);
        Assert.False(tracker.TryTake(out _, out _));
        SetBattleFlags(gba, flags); // CB2_InitEndLinkBattle
        tracker.Update(gba);
        if (!tracker.TryTake(out var kind, out string payload)) return null;
        Assert.Equal(ResultKind.Battle, kind);
        return payload;
    }

    [Theory]
    [InlineData((byte)1, (byte)2, "host")]
    [InlineData((byte)2, (byte)1, "guest")]
    [InlineData((byte)(2 | 0x80), (byte)(1 | 0x80), "guest")] // the host ran from the battle
    [InlineData((byte)3, (byte)3, "draw")]
    public void Both_Players_Report_The_Same_Battle(byte hostOutcome, byte guestOutcome, string winner)
    {
        string? hostView = Battle(true, hostOutcome);
        string? guestView = Battle(false, guestOutcome);
        Assert.NotNull(hostView);
        Assert.Equal(hostView, guestView);

        var json = JsonSerializer.Deserialize<JsonElement>(hostView);
        Assert.Equal("pokemon-gen3", json.GetProperty("game").GetString());
        Assert.Equal(winner, json.GetProperty("winner").GetString());
        Assert.Equal("Mudkip", json.GetProperty("details").GetProperty("host").GetProperty("lead").GetString());
        Assert.Equal("Rayquaza", json.GetProperty("details").GetProperty("guest").GetProperty("lead").GetString());
    }

    [Fact]
    public void Double_Battles_Count()
    {
        Assert.NotNull(Battle(true, 1, EmeraldRam.Link | 1)); // BATTLE_TYPE_DOUBLE
    }

    [Theory]
    [InlineData(EmeraldRam.Link | EmeraldRam.Multi)]
    [InlineData(EmeraldRam.Link | 1 << 8)] // Battle Tower
    [InlineData(EmeraldRam.Link | EmeraldRam.Recorded)]
    [InlineData(EmeraldRam.LinkInBattle)] // not a link battle
    public void Other_Battles_Are_Ignored(uint flags)
    {
        var gba = Console();
        var tracker = new PokemonGen3Tracker(true);
        SetBattleFlags(gba, flags | EmeraldRam.LinkInBattle);
        tracker.Update(gba);
        SetOutcome(gba, 1);
        SetBattleFlags(gba, flags & ~EmeraldRam.LinkInBattle);
        tracker.Update(gba);
        Assert.False(tracker.TryTake(out _, out _));
    }

    [Fact]
    public void A_Battle_Cut_Short_Reports_Nothing() => Assert.Null(Battle(true, 0));

    [Fact]
    public void Wins_Add_Up_Over_The_Match()
    {
        var gba = Console();
        var tracker = new PokemonGen3Tracker(false);
        WriteParty(gba, EmeraldRam.PlayerParty, GuestParty);
        WriteParty(gba, EmeraldRam.EnemyParty, HostParty);
        foreach (byte outcome in new byte[] { 1, 1, 2 })
        {
            SetBattleFlags(gba, EmeraldRam.Link | EmeraldRam.LinkInBattle);
            SetOutcome(gba, 0); // BeginBattleIntro
            tracker.Update(gba);
            SetOutcome(gba, outcome);
            SetBattleFlags(gba, EmeraldRam.Link);
            tracker.Update(gba);
        }
        string last = "";
        int rounds = 0;
        while (tracker.TryTake(out _, out string payload)) (last, rounds) = (payload, rounds + 1);
        Assert.Equal(3, rounds);
        var score = JsonSerializer.Deserialize<JsonElement>(last).GetProperty("score");
        Assert.Equal(1, score.GetProperty("host").GetInt32());
        Assert.Equal(2, score.GetProperty("guest").GetInt32());
    }

    [Fact]
    public void Other_Languages_Are_Ignored()
    {
        var gba = Console("BPES"); // Spanish: the RAM is laid out differently
        var tracker = new PokemonGen3Tracker(true);
        SetBattleFlags(gba, EmeraldRam.Link | EmeraldRam.LinkInBattle);
        tracker.Update(gba);
        SetOutcome(gba, 1);
        SetBattleFlags(gba, EmeraldRam.Link);
        tracker.Update(gba);
        Assert.False(tracker.TryTake(out _, out _));
    }

    private static void SetTradeSlots(GameBoyAdvance gba, byte mine, byte theirs, bool linked = true)
    {
        Ram(gba, EmeraldRam.SelectedTradeMonPositions, 2)[0] = mine;
        Ram(gba, EmeraldRam.SelectedTradeMonPositions, 2)[1] = theirs;
        Ram(gba, EmeraldRam.ReceivedRemoteLinkPlayers, 1)[0] = linked ? (byte)1 : (byte)0;
    }

    /// <summary>Runs a trade of party slot <paramref name="mine"/> for the partner's <paramref name="theirs"/> as <c>TradeMons</c> does.</summary>
    private static (PokemonGen3Tracker Tracker, GameBoyAdvance Gba) Trade(bool host, Mon[] own, Mon[] partner, int mine, int theirs, bool linked = true)
    {
        var gba = Console();
        var tracker = new PokemonGen3Tracker(host);
        WriteParty(gba, EmeraldRam.PlayerParty, own);
        WriteParty(gba, EmeraldRam.EnemyParty, partner);
        SetTradeSlots(gba, 255, 0, linked); // trade menu: nothing chosen yet
        tracker.Update(gba);
        SetTradeSlots(gba, (byte)mine, (byte)(theirs + EmeraldRam.PartySize), linked); // CB_WaitToStartTrade
        tracker.Update(gba);
        tracker.Update(gba);
        Assert.False(tracker.TryTake(out _, out _));

        WriteMon(gba, EmeraldRam.PlayerParty + (uint)(mine * Gen3Mon.Size), partner[theirs]);
        WriteMon(gba, EmeraldRam.EnemyParty + (uint)(theirs * Gen3Mon.Size), own[mine]);
        tracker.Update(gba);
        return (tracker, gba);
    }

    [Fact]
    public void Both_Players_Report_The_Same_Trade()
    {
        string Observe(bool host, Mon[] own, Mon[] partner, int mine, int theirs)
        {
            var (tracker, gba) = Trade(host, own, partner, mine, theirs);
            Assert.True(tracker.TryTake(out var kind, out string payload));
            Assert.Equal(ResultKind.Trade, kind);
            // A trade evolution changes the received Pokémon afterwards, and the slots are cleared: no second report.
            WriteMon(gba, EmeraldRam.PlayerParty + (uint)(mine * Gen3Mon.Size), partner[theirs] with { Species = 1 });
            tracker.Update(gba);
            SetTradeSlots(gba, 255, (byte)(theirs + EmeraldRam.PartySize));
            tracker.Update(gba);
            Assert.False(tracker.TryTake(out _, out _));
            return payload;
        }

        // The host trades its Pikachu (slot 1) for the guest's Rayquaza (slot 0).
        string hostView = Observe(true, HostParty, GuestParty, 1, 0);
        string guestView = Observe(false, GuestParty, HostParty, 0, 1);
        Assert.Equal(hostView, guestView);

        var json = JsonSerializer.Deserialize<JsonElement>(hostView);
        Assert.Equal(25, json.GetProperty("host").GetProperty("species").GetInt32());
        Assert.Equal("Pikachu", json.GetProperty("host").GetProperty("name").GetString());
        Assert.Equal(12, json.GetProperty("host").GetProperty("level").GetInt32());
        Assert.Equal(0x1111, json.GetProperty("host").GetProperty("otId").GetInt32());
        Assert.Equal("Rayquaza", json.GetProperty("guest").GetProperty("name").GetString());
        Assert.Equal(0x2222, json.GetProperty("guest").GetProperty("otId").GetInt32());
    }

    [Fact]
    public void Eggs_Trade_As_Eggs()
    {
        var (tracker, _) = Trade(true, HostParty, GuestParty, 0, 1);
        Assert.True(tracker.TryTake(out _, out string payload));
        var json = JsonSerializer.Deserialize<JsonElement>(payload);
        Assert.Equal("Egg", json.GetProperty("host").GetProperty("name").GetString());
        Assert.Equal("Bulbasaur", json.GetProperty("guest").GetProperty("name").GetString());
    }

    [Fact]
    public void In_Game_Trades_Are_Not_Reported()
    {
        // CB2_InitInGameTrade puts the NPC's Pokémon in gEnemyParty[0] (position 6) with no link up.
        var (tracker, _) = Trade(true, HostParty, GuestParty, 1, 0, linked: false);
        Assert.False(tracker.TryTake(out _, out _));
    }

    [Fact]
    public void Emerald_Gets_The_Tracker()
    {
        Assert.Equal(GameKeys.PokemonGen3, GameResultTrackers.For(Console().Cartridge, isHost: true)?.GameKey);
        Assert.Contains(GameResultTrackers.Supported, game => game.Key == GameKeys.PokemonGen3);
        var other = GbaTestRoms.Create([GbaTestRoms.ArmBranchToSelf], title: "POKEMON FIRE");
        Assert.Null(GameResultTrackers.For(GbaCartridge.Load(other), isHost: true));
    }

    [Fact]
    public void Encrypted_Species_Decrypt_For_Every_Substructure_Order()
    {
        var gba = Console();
        for (uint order = 0; order < 24; order++)
        {
            var mon = new Mon(277 + (int)order, (int)order + 1, order + 24u * 0x00A5_A5A5, 0x00F0_0042 + order);
            WriteMon(gba, EmeraldRam.PlayerParty, mon);
            Assert.True(Gen3Mon.TryRead(gba, EmeraldRam.PlayerParty, out int species, out int level, out _, out int otId));
            Assert.Equal((mon.Species, mon.Level, 0x0042 + (int)order), (species, level, otId));
        }
        Ram(gba, EmeraldRam.PlayerParty + 0x20, 1)[0] ^= 1; // corrupt a byte: the checksum no longer matches
        Assert.False(Gen3Mon.TryRead(gba, EmeraldRam.PlayerParty, out _, out _, out _, out _));
    }

    [Theory]
    [InlineData(1, "Bulbasaur")]
    [InlineData(251, "Celebi")]
    [InlineData(252, "?")]
    [InlineData(276, "?")]
    [InlineData(277, "Treecko")]
    [InlineData(280, "Torchic")]
    [InlineData(406, "Rayquaza")]
    [InlineData(410, "Deoxys")]
    [InlineData(411, "Chimecho")]
    [InlineData(412, "Egg")]
    [InlineData(413, "#413")]
    [InlineData(0, "#0")]
    public void Gen3_Species_Use_The_Internal_Index(int species, string name) =>
        Assert.Equal(name, PokemonNames.Name(3, species));
}

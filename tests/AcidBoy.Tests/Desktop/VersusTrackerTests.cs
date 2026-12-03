using System.Text.Json;
using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Desktop.Online;
using AcidBoy.Desktop.Online.Games;
using AcidBoy.Online;
using AcidBoy.Tests.Core;

namespace AcidBoy.Tests.Desktop;

public class VersusTrackerTests
{
    private static GameBoy Console() => LinkTests.Create([0x18, 0xFE]);

    private static void Set(GameBoy gb, params (ushort Address, int Value)[] values)
    {
        foreach (var (address, value) in values) gb.Bus.Write(address, (byte)value);
    }

    private static List<(ResultKind Kind, string Payload)> Drain(IGameResultTracker tracker)
    {
        var list = new List<(ResultKind, string)>();
        while (tracker.TryTake(out var kind, out string payload)) list.Add((kind, payload));
        return list;
    }

    private static JsonElement Json(string payload) => JsonSerializer.Deserialize<JsonElement>(payload);

    /// <summary>One Tetris round end on a console: end of game, init victory/defeat, then the result screen.</summary>
    private static void TetrisRound(GameBoy gb, TetrisTracker tracker, bool won, bool draw, int ours, int theirs)
    {
        Set(gb, (TetrisTracker.GameState, 0x1A), (TetrisTracker.OurWins, ours), (TetrisTracker.TheirWins, theirs));
        tracker.Update(gb);
        Set(gb, (TetrisTracker.GameState, TetrisTracker.EndOfGame));
        tracker.Update(gb);
        Set(gb, (TetrisTracker.GameState, won ? TetrisTracker.InitVictory : TetrisTracker.InitDefeat));
        tracker.Update(gb);
        // The init state's handler counts the win (unless the round was a draw) and shows the result screen.
        if (!draw) Set(gb, won ? (TetrisTracker.OurWins, ours + 1) : (TetrisTracker.TheirWins, theirs + 1));
        Set(gb, (TetrisTracker.GameState, won ? TetrisTracker.VictoryScreen : TetrisTracker.DefeatScreen));
        tracker.Update(gb);
    }

    [Fact]
    public void Tetris_Rounds_Are_Reported_Identically_By_Both_Players()
    {
        var hostGb = Console();
        var guestGb = Console();
        var host = new TetrisTracker(isHost: true);
        var guest = new TetrisTracker(isHost: false);

        TetrisRound(hostGb, host, won: true, draw: false, ours: 0, theirs: 0); // the host wins round 1
        TetrisRound(guestGb, guest, won: false, draw: false, ours: 0, theirs: 0);

        var h = Drain(host);
        var g = Drain(guest);
        Assert.Equal(h, g);
        Assert.Equal(ResultKind.Battle, Assert.Single(h).Kind);
        var round = Json(h[0].Payload);
        Assert.Equal("tetris", round.GetProperty("game").GetString());
        Assert.Equal(1, round.GetProperty("round").GetInt32());
        Assert.Equal("host", round.GetProperty("winner").GetString());
        Assert.Equal(1, round.GetProperty("score").GetProperty("host").GetInt32());
        Assert.Equal(0, round.GetProperty("score").GetProperty("guest").GetInt32());
    }

    [Fact]
    public void A_Tetris_Draw_Counts_For_Nobody()
    {
        var gb = Console();
        var tracker = new TetrisTracker(isHost: true);
        TetrisRound(gb, tracker, won: true, draw: true, ours: 2, theirs: 1);
        var round = Json(Assert.Single(Drain(tracker)).Payload);
        Assert.Equal("draw", round.GetProperty("winner").GetString());
        Assert.Equal(2, round.GetProperty("score").GetProperty("host").GetInt32());
    }

    [Fact]
    public void The_Fifth_Tetris_Win_Ends_The_Set()
    {
        var gb = Console();
        var tracker = new TetrisTracker(isHost: false);
        TetrisRound(gb, tracker, won: true, draw: false, ours: 4, theirs: 3);
        var results = Drain(tracker);
        Assert.Equal([ResultKind.Battle, ResultKind.Set], results.Select(r => r.Kind));
        var set = Json(results[1].Payload);
        Assert.Equal("guest", set.GetProperty("winner").GetString()); // this console is the guest and won
        Assert.Equal(5, set.GetProperty("score").GetProperty("guest").GetInt32());
        Assert.Equal(3, set.GetProperty("score").GetProperty("host").GetInt32());

        // The next set numbers its rounds from 1 again.
        TetrisRound(gb, tracker, won: false, draw: false, ours: 0, theirs: 0);
        Assert.Equal(1, Json(Assert.Single(Drain(tracker)).Payload).GetProperty("round").GetInt32());
    }

    /// <summary>One Dr. Mario round end: RoundEndSync, then LevelCleared/GameOver/RoundDraw, then RoundOver.</summary>
    private static void DrMarioRound(GameBoy gb, DrMarioTracker tracker, bool? won, int mine, int theirs)
    {
        Set(gb, (DrMarioTracker.TwoPlayer, 1), (DrMarioTracker.GameState, 0x04), (DrMarioTracker.Wins1, mine), (DrMarioTracker.Wins2, theirs));
        tracker.Update(gb);
        Set(gb, (DrMarioTracker.GameState, DrMarioTracker.RoundEndSync));
        tracker.Update(gb);
        byte decided = won switch { true => DrMarioTracker.LevelCleared, false => DrMarioTracker.GameOver, _ => DrMarioTracker.RoundDraw };
        Set(gb, (DrMarioTracker.GameState, decided));
        tracker.Update(gb);
        if (won == true) Set(gb, (DrMarioTracker.Wins1, mine + 1));
        if (won == false) Set(gb, (DrMarioTracker.Wins2, theirs + 1));
        Set(gb, (DrMarioTracker.GameState, DrMarioTracker.RoundOver));
        tracker.Update(gb);
    }

    [Fact]
    public void Dr_Mario_Rounds_Draws_And_The_Match_Are_Detected()
    {
        var gb = Console();
        var tracker = new DrMarioTracker(isHost: true);
        DrMarioRound(gb, tracker, won: false, mine: 0, theirs: 0);
        DrMarioRound(gb, tracker, won: null, mine: 0, theirs: 1);
        DrMarioRound(gb, tracker, won: true, mine: 2, theirs: 1);
        var results = Drain(tracker);

        Assert.Equal([ResultKind.Battle, ResultKind.Battle, ResultKind.Battle, ResultKind.Set], results.Select(r => r.Kind));
        Assert.Equal("guest", Json(results[0].Payload).GetProperty("winner").GetString());
        Assert.Equal("draw", Json(results[1].Payload).GetProperty("winner").GetString());
        Assert.Equal("host", Json(results[3].Payload).GetProperty("winner").GetString());
        Assert.Equal(3, Json(results[3].Payload).GetProperty("score").GetProperty("host").GetInt32());
        Assert.Equal("dr-mario", Json(results[3].Payload).GetProperty("game").GetString());
    }

    [Fact]
    public void Dr_Mario_Single_Player_Is_Ignored()
    {
        var gb = Console();
        var tracker = new DrMarioTracker(isHost: true);
        DrMarioRound(gb, tracker, won: true, mine: 0, theirs: 0);
        Set(gb, (DrMarioTracker.TwoPlayer, 0), (DrMarioTracker.GameState, DrMarioTracker.RoundEndSync));
        tracker.Update(gb);
        Set(gb, (DrMarioTracker.GameState, DrMarioTracker.RoundOver), (DrMarioTracker.Wins1, 2));
        tracker.Update(gb);
        Assert.Single(Drain(tracker)); // only the 2-player round
    }

    [Fact]
    public void Pokemon_Battles_Report_The_Leads_By_Name()
    {
        var layout = PokemonLayout.RedBlue;
        string Battle(bool isHost, int mine, int theirs, int result)
        {
            var gb = Console();
            var tracker = new PokemonTracker(layout, isHost);
            Set(gb, (layout.LinkState, layout.Battling), (layout.InBattle, 0));
            tracker.Update(gb);
            Set(gb, (layout.PartySpecies, mine), (layout.EnemyPartySpecies, theirs), (layout.InBattle, 2));
            tracker.Update(gb);
            Set(gb, (layout.BattleResult, result), (layout.InBattle, 0));
            tracker.Update(gb);
            Assert.True(tracker.TryTake(out var kind, out string payload));
            Assert.Equal(ResultKind.Battle, kind);
            return payload;
        }

        // The host leads with Pikachu (internal index 84) and wins; the guest leads with Squirtle (177).
        string hostView = Battle(isHost: true, mine: 84, theirs: 177, result: 0);
        string guestView = Battle(isHost: false, mine: 177, theirs: 84, result: 1);
        Assert.Equal(hostView, guestView);
        var details = Json(hostView).GetProperty("details");
        Assert.Equal("Pikachu", details.GetProperty("host").GetProperty("lead").GetString());
        Assert.Equal("Squirtle", details.GetProperty("guest").GetProperty("lead").GetString());
        Assert.Equal("Round 1: you won (1-0), Pikachu vs Squirtle", MatchResults.Describe(ResultKind.Battle, hostView, wasHost: true));
    }

    [Theory]
    [InlineData("TETRIS", "tetris")]
    [InlineData("DR.MARIO", "dr-mario")]
    [InlineData("DR. MARIO", "dr-mario")]
    [InlineData("POKEMON BLUE", "pokemon-gen1")]
    [InlineData("PM_CRYSTAL", "pokemon-gen2")]
    [InlineData("KIRBY", null)]
    public void Trackers_Are_Picked_By_Title(string title, string? key)
    {
        var header = new CartridgeHeader
        {
            Title = title, CgbFlag = 0, CartridgeType = 0, RomSize = 0x8000, RamSize = 0,
            HeaderChecksum = 0, SgbFlag = 0, OldLicensee = 0, HeaderChecksumValid = true,
        };
        Assert.Equal(key, GameResultTrackers.For(header, isHost: true)?.GameKey);
    }

    [Fact]
    public void Set_Results_Are_Announced_From_The_Players_Side()
    {
        const string set = """{"game":"tetris","round":8,"winner":"guest","score":{"host":3,"guest":5}}""";
        Assert.Equal("You won the set 5-3 (Tetris)", MatchResults.SetAnnouncement(set, wasHost: false));
        Assert.Equal("You lost the set 3-5 (Tetris)", MatchResults.SetAnnouncement(set, wasHost: true));
    }

    [Fact]
    public void Ram_Dumps_Round_Trip_And_Diff_Shows_What_Changed()
    {
        var gb = Console();
        string dir = Path.Combine(Path.GetTempPath(), "acidboy-ramdump-" + Guid.NewGuid().ToString("N"));
        try
        {
            gb.Bus.Write(0xC010, 0x01);
            gb.Bus.Write(0xFFD7, 0x02);
            string before = RamDump.Save(gb, "TETRIS", dir);
            gb.Bus.Write(0xC010, 0x05);
            gb.Bus.Write(0xD001, 0x03);
            gb.Bus.Write(0xFFD7, 0x03);
            string after = RamDump.Save(gb, "TETRIS", dir);

            var a = RamDump.Load(before);
            Assert.Equal("TETRIS", a.Title);
            var lines = RamDump.Diff(a, RamDump.Load(after));
            Assert.Equal(["C010: 01 -> 05", "D001: 00 -> 03", "FFD7: 02 -> 03"], lines);

            var output = new StringWriter();
            Assert.Equal(0, RamDump.RunDiff(before, after, output));
            Assert.StartsWith("TETRIS: 3 byte(s) differ", output.ToString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Peek_Reads_High_Ram_Work_Ram_And_Echo_Without_Side_Effects()
    {
        var gb = Console();
        gb.Bus.Write(0xFFE1, 0x42);
        gb.Bus.Write(0xC123, 0x17);
        Assert.Equal(0x42, gb.Bus.Peek(0xFFE1));
        Assert.Equal(0x17, gb.Bus.Peek(0xC123));
        Assert.Equal(0x17, gb.Bus.Peek(0xE123)); // echo of $C123
        Assert.Throws<ArgumentOutOfRangeException>(() => gb.Bus.Peek(0xFF00)); // I/O registers can have side effects
    }
}

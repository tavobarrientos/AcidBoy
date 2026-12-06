using System.Net.Http;
using System.Text.Json;
using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Desktop;
using AcidBoy.Desktop.Online;
using AcidBoy.Desktop.Online.Games;
using AcidBoy.Online;
using AcidBoy.Tests.Core;

namespace AcidBoy.Tests.Desktop;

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

public class OAuthLoopbackTests
{
    [Fact]
    public async Task The_Code_From_The_Browser_Redirect_Is_Returned()
    {
        string? opened = null;
        var loopback = new OAuthLoopback
        {
            // Plays the browser and server: follow the start URL's redirect_uri with a code and the same state.
            OpenBrowser = url =>
            {
                opened = url;
                var query = OAuthLoopback.ParseQuery(new Uri(url).Query.TrimStart('?'));
                _ = Task.Run(async () =>
                {
                    using var http = new HttpClient();
                    await http.GetAsync(query["redirect_uri"].Replace("/callback", "/favicon.ico"));
                    await http.GetAsync($"{query["redirect_uri"]}?code=abc%2Bdef&state={query["state"]}");
                });
            },
        };

        var result = await loopback.SignInAsync(new Uri("https://acidboy.example/"), "github", new CancellationTokenSource(10_000).Token);
        Assert.Equal("abc+def", result.Code);
        Assert.StartsWith("https://acidboy.example/auth/github/start?redirect_uri=http%3A%2F%2F127.0.0.1%3A", opened);
        Assert.Contains("code_challenge=", opened);
        Assert.True(result.CodeVerifier.Length >= 43);
    }
}

public class OnlineSettingsTests
{
    private static Settings LoadJson(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), $"acidboy-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            return Settings.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void There_Is_No_Server_Until_The_Player_Adds_One()
    {
        var settings = LoadJson("{}");
        Assert.Empty(settings.OnlineServers);
        Assert.Null(settings.CurrentServer);
    }

    [Fact]
    public void The_Old_Single_Server_And_Its_Sign_In_Become_The_First_Entry()
    {
        var settings = LoadJson("""
            { "OnlineServerUrl": "http://play.example.org", "OnlineRefreshToken": "saved-token" }
            """);
        var entry = Assert.Single(settings.OnlineServers);
        Assert.Equal("http://play.example.org/", entry.Url);
        Assert.Equal("saved-token", entry.RefreshToken);
        Assert.Same(entry, settings.CurrentServer);
        Assert.Null(settings.OnlineServerUrl); // not written back
        Assert.Null(settings.OnlineRefreshToken);
    }

    [Fact]
    public void The_Old_Default_Nobody_Signed_In_To_Is_Dropped()
    {
        Assert.Empty(LoadJson("""{ "OnlineServerUrl": "http://localhost:5280/" }""").OnlineServers);
        Assert.Single(LoadJson("""{ "OnlineServerUrl": "http://localhost:5280/", "OnlineRefreshToken": "t" }""").OnlineServers);
    }

    [Fact]
    public void Server_Lists_Are_Cleaned_Up()
    {
        var settings = LoadJson("""
            {
              "OnlineServers": [
                { "Url": "https://a.example", "Name": "A", "RefreshToken": "" },
                { "Url": "https://A.example/" },
                { "Url": "ftp://bad" },
                { "Url": "http://b.example:5280", "Name": " " }
              ],
              "OnlineCurrentServer": "https://gone.example/"
            }
            """);
        Assert.Equal(["https://a.example/", "http://b.example:5280/"], settings.OnlineServers.Select(s => s.Url));
        Assert.Null(settings.OnlineServers[0].RefreshToken);
        Assert.Null(settings.OnlineServers[1].Name);
        Assert.Equal("https://a.example/", settings.CurrentServer!.Url); // a missing current server falls back to the first
    }

    [Fact]
    public void Servers_Are_Added_Found_And_Removed()
    {
        var settings = LoadJson("{}");
        var a = settings.AddServer(new Uri("https://a.example/"), "A");
        var b = settings.AddServer(new Uri("https://b.example/"), "B");
        Assert.Same(b, settings.CurrentServer);
        Assert.Same(a, settings.AddServer(new Uri("https://A.EXAMPLE/"), null)); // the same server; its name stays
        Assert.Equal("A", a.Name);
        Assert.Same(a, settings.FindServer(new Uri("https://a.example/")));

        settings.RemoveServer(new Uri("https://a.example/"));
        Assert.Same(b, settings.CurrentServer);
        settings.RemoveServer(new Uri("https://b.example/"));
        Assert.Null(settings.CurrentServer);
    }

    [Theory]
    [InlineData(OnlineProtocol.Version, null)]
    [InlineData(OnlineProtocol.Version - 1, "This server is older")]
    [InlineData(OnlineProtocol.Version + 1, "This server is newer")]
    public void Servers_With_Another_Protocol_Version_Are_Refused(int version, string? problem)
    {
        string? found = OnlineClient.CompatibilityProblem(new ServerInfoDto("S", null, "1.0", version, false, false));
        if (problem is null) Assert.Null(found);
        else Assert.StartsWith(problem, found);
    }

    [Theory]
    [InlineData("https://play.example.org/", false)]
    [InlineData("http://localhost:5280/", false)]
    [InlineData("http://127.0.0.1:5280/", false)]
    [InlineData("http://192.168.1.20:5280/", false)]
    [InlineData("http://10.0.0.7/", false)]
    [InlineData("http://172.20.0.2/", false)]
    [InlineData("http://gameboy.local/", false)]
    [InlineData("http://play.example.org/", true)]
    [InlineData("http://203.0.113.9/", true)]
    [InlineData("http://172.32.0.1/", true)]
    public void Passwords_To_Plain_Http_On_The_Internet_Are_Flagged(string server, bool insecure) =>
        Assert.Equal(insecure, OnlineClient.IsInsecure(new Uri(server)));

    [Theory]
    [InlineData("localhost:5000", "http://localhost:5000/")]
    [InlineData("192.168.1.20:5280", "http://192.168.1.20:5280/")]
    [InlineData("gameboy.local", "http://gameboy.local/")]
    [InlineData("acidboy.example.com", "https://acidboy.example.com/")]
    [InlineData("http://acidboy.example.com", "http://acidboy.example.com/")]
    [InlineData("https://acidboy.example", "https://acidboy.example/")]
    [InlineData("https://example.com/acidboy", "https://example.com/acidboy/")]
    [InlineData("ftp://example.com", null)]
    [InlineData("", null)]
    public void Server_Addresses_Are_Normalized(string text, string? expected) =>
        Assert.Equal(expected, Settings.ParseServerUrl(text)?.AbsoluteUri);

    [Fact]
    public void Secrets_Round_Trip_And_Garbage_Is_Rejected()
    {
        string stored = SecretProtector.Protect("refresh-token");
        if (OperatingSystem.IsWindows()) Assert.DoesNotContain("refresh-token", stored); // DPAPI-encrypted
        Assert.Equal("refresh-token", SecretProtector.Unprotect(stored));
        Assert.Null(SecretProtector.Unprotect("dpapi:not-base64!"));
        Assert.Null(SecretProtector.Unprotect(null));
    }
}

public class TextEditingTests
{
    [Fact]
    public void Unicode_Is_Kept_Only_When_The_Font_Supports_It()
    {
        Assert.Equal("José ñ", AcidBoy.Desktop.Ui.TextEditing.Append("", "José ñ", 50, unicode: true));
        Assert.Equal("Jos ", AcidBoy.Desktop.Ui.TextEditing.Append("", "José ", 50, unicode: false));
    }

    [Fact]
    public void Pasted_Control_Characters_Are_Dropped_And_Length_Is_Capped()
    {
        Assert.Equal("ab", AcidBoy.Desktop.Ui.TextEditing.Append("", "a\r\nb\t", 50, unicode: true));
        Assert.Equal("abc", AcidBoy.Desktop.Ui.TextEditing.Append("ab", "cdef", 3, unicode: true));
        Assert.Equal("a", AcidBoy.Desktop.Ui.TextEditing.Append("a", "😀", 2, unicode: true)); // a surrogate pair needs 2 chars
    }

    [Fact]
    public void Backspace_Removes_Whole_Characters()
    {
        Assert.Equal("Jos", AcidBoy.Desktop.Ui.TextEditing.RemoveLast("José"));
        Assert.Equal("Jos", AcidBoy.Desktop.Ui.TextEditing.RemoveLast("Jose" + "́")); // e + combining accent is one letter
        Assert.Equal("hi ", AcidBoy.Desktop.Ui.TextEditing.RemoveLast("hi 😀"));
        Assert.Equal("", AcidBoy.Desktop.Ui.TextEditing.RemoveLast(""));
    }
}

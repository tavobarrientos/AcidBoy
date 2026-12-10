using System.Net;
using AcidBoy.Client;
using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

public sealed class GameDatabaseTests : IDisposable
{
    private const string GbDat = """
        clrmamepro (
        	name "Nintendo - Game Boy"
        )

        game (
        	name "Pokemon - Red Version (USA, Europe) (SGB Enhanced)"
        	region "USA / Europe"
        	rom ( name "Pokemon - Red Version (USA, Europe) (SGB Enhanced).gb" size 1048576 crc 9F7FDD53 sha1 EA9BCAE617FDF159B045185467AE58B2E4A48B9A serial "APAU" )
        )

        game (
        	name "Legend of Zelda, The - Link's Awakening (USA, Europe) (Rev 2)"
        	rom ( name "x.gb" size 524288 sha1 1111111111111111111111111111111111111111 )
        )
        """;

    private const string GbcDat = """
        game (
        	name "Pokemon - Crystal Version (USA, Europe) (Rev 1)"
        	rom ( name "y.gbc" size 2097152 sha1 2222222222222222222222222222222222222222 )
        )
        """;

    private const string GbaDat = """
        game (
        	name "Golden Sun (USA, Europe)"
        	rom ( name "Golden Sun (USA, Europe).gba" size 8388608 sha1 4444444444444444444444444444444444444444 )
        )
        """;

    private readonly string _cache = Path.Combine(Path.GetTempPath(), "acidboy-gamedb-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }

    private sealed class FakeHttp(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Datfiles(Uri uri) => uri.AbsolutePath switch
    {
        var p when p.EndsWith("Game%20Boy%20Advance.dat") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(GbaDat) },
        var p when p.EndsWith("Game%20Boy%20Color.dat") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(GbcDat) },
        var p when p.EndsWith("Game%20Boy.dat") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(GbDat) },
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    };

    [Theory]
    [InlineData("Pokemon - Red Version (USA, Europe) (SGB Enhanced)", "Pokemon - Red Version")]
    [InlineData("Legend of Zelda, The - Link's Awakening (USA, Europe) (Rev 2)", "The Legend of Zelda - Link's Awakening")]
    [InlineData("Tetris (World) (Rev 1)", "Tetris")]
    [InlineData("Wario Land II [b]", "Wario Land II")]
    [InlineData("(Unknown)", "(Unknown)")]
    public void Friendly_Names_Drop_Tags_And_Move_Articles(string name, string friendly) =>
        Assert.Equal(friendly, GameDatabase.FriendlyName(name));

    [Theory]
    [InlineData("Tetris (World) (Rev 1).gb", "Tetris (World) (Rev 1)")]
    [InlineData("tetris.gb", null)]
    [InlineData("my game (copy).gbc", "my game (copy)")]
    [InlineData("Pokemon - Crystal Version (USA, Europe) (Rev A) [C][!].gbc", "Pokemon - Crystal Version (USA, Europe) (Rev A)")]
    public void Only_No_Intro_Style_File_Names_Give_A_Name(string file, string? name) =>
        Assert.Equal(name, GameDatabase.NameFromFileName(file));

    [Fact]
    public void Header_Titles_Become_Title_Case() =>
        Assert.Equal("Pm Crystal", GameDatabase.FromHeaderTitle("PM_CRYSTAL"));

    [Fact]
    public void Cover_Urls_Follow_Libretro_Naming()
    {
        Assert.Equal(
            "https://raw.githubusercontent.com/libretro-thumbnails/Nintendo_-_Game_Boy/master/Named_Boxarts/"
            + "Pokemon%20-%20Red%20Version%20%28USA%2C%20Europe%29%20%28SGB%20Enhanced%29.png",
            GameDatabase.CoverUrl(new CatalogEntry("Pokemon - Red Version (USA, Europe) (SGB Enhanced)", GamePlatform.GameBoy)));
        Assert.EndsWith("Nintendo_-_Game_Boy_Color/master/Named_Boxarts/Q_%20A_B.png",
            GameDatabase.CoverUrl(new CatalogEntry("Q: A/B", GamePlatform.GameBoyColor)));
        Assert.Equal("https://raw.githubusercontent.com/libretro-thumbnails/Nintendo_-_Game_Boy_Advance/master/Named_Boxarts/Golden%20Sun%20%28USA%2C%20Europe%29.png",
            GameDatabase.CoverUrl(new CatalogEntry("Golden Sun (USA, Europe)", GamePlatform.GameBoyAdvance)));
    }

    [Fact]
    public async Task Game_Boy_Advance_Games_Are_Found_In_Their_Own_Database()
    {
        var http = new FakeHttp(Datfiles);
        var db = new GameDatabase(new HttpClient(http), _cache);

        Assert.Equal(new CatalogEntry("Golden Sun (USA, Europe)", GamePlatform.GameBoyAdvance),
            await db.LookUpAsync("4444444444444444444444444444444444444444", GamePlatform.GameBoyAdvance));
        Assert.Null(await db.LookUpAsync("EA9BCAE617FDF159B045185467AE58B2E4A48B9A", GamePlatform.GameBoyAdvance)); // not a GBA game
        Assert.Equal("Golden Sun (USA, Europe)",
            (await db.LookUpByFileNameAsync("Golden Sun (Europe) (En,Fr,De).gba", GamePlatform.GameBoyAdvance))?.Name);
        Assert.All(http.Requests, uri => Assert.EndsWith("Game%20Boy%20Advance.dat", uri.AbsolutePath));
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task Game_Boy_Lookups_Never_Download_The_Advance_Database()
    {
        var http = new FakeHttp(Datfiles);
        var db = new GameDatabase(new HttpClient(http), _cache);

        Assert.Null(await db.LookUpAsync("4444444444444444444444444444444444444444")); // a GBA hash, asked as a Game Boy game
        Assert.NotNull(await db.LookUpAsync("2222222222222222222222222222222222222222", GamePlatform.GameBoy)); // falls back to Color
        Assert.NotNull(await db.LookUpAsync("1111111111111111111111111111111111111111", GamePlatform.GameBoyColor));
        Assert.Null(await db.LookUpByFileNameAsync("Golden Sun (USA, Europe).gba"));
        Assert.DoesNotContain(http.Requests, uri => uri.AbsolutePath.Contains("Advance"));
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task A_Game_Boy_Hit_Downloads_Only_Its_Own_Database()
    {
        var http = new FakeHttp(Datfiles);
        var db = new GameDatabase(new HttpClient(http), _cache);
        Assert.NotNull(await db.LookUpAsync("EA9BCAE617FDF159B045185467AE58B2E4A48B9A", GamePlatform.GameBoy));
        Assert.EndsWith("Game%20Boy.dat", Assert.Single(http.Requests).AbsolutePath);
    }

    [Fact]
    public async Task Games_Are_Found_By_Rom_Hash_In_Either_Database()
    {
        var http = new FakeHttp(Datfiles);
        var db = new GameDatabase(new HttpClient(http), _cache);

        var red = await db.LookUpAsync("EA9BCAE617FDF159B045185467AE58B2E4A48B9A");
        Assert.Equal(new CatalogEntry("Pokemon - Red Version (USA, Europe) (SGB Enhanced)", GamePlatform.GameBoy), red);
        var crystal = await db.LookUpAsync("2222222222222222222222222222222222222222");
        Assert.Equal(GamePlatform.GameBoyColor, crystal!.Platform);
        Assert.Null(await db.LookUpAsync("3333333333333333333333333333333333333333"));
        Assert.Equal(2, http.Requests.Count); // each database downloaded once
    }

    [Fact]
    public async Task Cached_Databases_Are_Reused_And_Survive_Going_Offline()
    {
        await new GameDatabase(new HttpClient(new FakeHttp(Datfiles)), _cache).LookUpAsync("00");

        var offline = new FakeHttp(_ => throw new HttpRequestException("offline"));
        var stale = new GameDatabase(new HttpClient(offline), _cache, new FixedTime(DateTimeOffset.UtcNow.AddDays(60)));
        Assert.NotNull(await stale.LookUpAsync("1111111111111111111111111111111111111111"));
        Assert.Equal(2, offline.Requests.Count); // tried to refresh both, fell back to the cache

        var fresh = new FakeHttp(Datfiles);
        await new GameDatabase(new HttpClient(fresh), _cache).LookUpAsync("00");
        Assert.Empty(fresh.Requests);
    }

    [Theory]
    [InlineData("Pokemon - Crystal Version (USA, Europe) (Rev A).gbc", "Pokemon - Crystal Version (USA, Europe) (Rev 1)")]
    [InlineData("Pokemon - Crystal Version (USA, Europe) (Rev 1).gbc", "Pokemon - Crystal Version (USA, Europe) (Rev 1)")]
    [InlineData("Pokemon - Crystal Version (Japan).gbc", "Pokemon - Crystal Version (USA, Europe) (Rev 1)")]
    [InlineData("crystal.gbc", null)]
    [InlineData("Unknown Game (USA).gb", null)]
    public async Task Unlisted_Roms_Match_By_File_Name(string file, string? expected)
    {
        var db = new GameDatabase(new HttpClient(new FakeHttp(Datfiles)), _cache);
        Assert.Equal(expected, (await db.LookUpByFileNameAsync(file))?.Name);
    }

    [Fact]
    public async Task Box_Art_Symlinks_Are_Followed()
    {
        var http = new FakeHttp(uri => Uri.UnescapeDataString(uri.AbsolutePath) switch
        {
            var p when p.EndsWith("/Game (USA, Europe) (Rev 1).png") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Game (USA).png") },
            var p when p.EndsWith("/Game (USA).png") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]) },
            var p when p.EndsWith("/Loop (World).png") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Loop (World).png") },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var db = new GameDatabase(new HttpClient(http), _cache);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], await db.DownloadCoverAsync(new CatalogEntry("Game (USA, Europe) (Rev 1)", GamePlatform.GameBoyColor)));
        Assert.Contains("Nintendo_-_Game_Boy_Color/master/Named_Boxarts/Game%20%28USA%29.png", http.Requests[1].AbsoluteUri);
        Assert.Null(await db.DownloadCoverAsync(new CatalogEntry("Loop (World)", GamePlatform.GameBoy)));
    }

    [Fact]
    public async Task Missing_Box_Art_Is_Null()
    {
        var http = new FakeHttp(uri => uri.AbsolutePath.Contains("Named_Boxarts/Tetris")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var db = new GameDatabase(new HttpClient(http), _cache);
        Assert.Equal([1, 2, 3], await db.DownloadCoverAsync(new CatalogEntry("Tetris (World)", GamePlatform.GameBoy)));
        Assert.Null(await db.DownloadCoverAsync(new CatalogEntry("Nothing (World)", GamePlatform.GameBoy)));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

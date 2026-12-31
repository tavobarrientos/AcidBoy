using AcidBoy.Core;
using AcidBoy.GB.Cartridges;

namespace AcidBoy.Tests.Client;

public sealed class GameLibraryTests : IDisposable
{
    private static Cartridge Ram(EmulatorSession session) => (Cartridge)session.Media;

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "acidboy-library-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static byte[] Rom(byte marker = 0)
    {
        byte[] rom = TestRoms.Create(0x03, romBanks: 4, ramSizeCode: 0x02);
        rom[0x200] = marker; // a different ROM, same header
        return rom;
    }

    [Fact]
    public void Added_Games_Are_Copied_And_Remembered()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "Picked File.gb");

        Assert.Equal("TESTROM", game.Title);
        Assert.Equal("Picked File.gb", game.FileName);
        Assert.Equal(40, game.Sha1.Length);
        Assert.True(File.Exists(library.RomPath(game)));

        var reopened = new GameLibrary(_root, _time);
        Assert.Equal(game, Assert.Single(reopened.Games));
    }

    [Fact]
    public void Adding_The_Same_Rom_Twice_Keeps_One_Entry()
    {
        var library = new GameLibrary(_root, _time);
        var first = library.Add(Rom(), "a.gb");
        var second = library.Add(Rom(), "copy of a.gb");
        Assert.Equal(first, second);
        Assert.Single(library.Games);
    }

    [Fact]
    public void Files_The_Emulator_Cannot_Run_Are_Refused()
    {
        var library = new GameLibrary(_root, _time);
        Assert.Throws<NotSupportedException>(() => library.Add(new byte[100], "tiny.gb")); // no core recognizes it
        byte[] unsupported = TestRoms.Create(0x01, romBanks: 2);
        unsupported[0x147] = 0x22; // MBC7
        Assert.Throws<NotSupportedException>(() => library.Add(unsupported, "mbc7.gb"));
        Assert.Empty(library.Games);
    }

    [Fact]
    public void Recently_Played_Games_Come_First()
    {
        var library = new GameLibrary(_root, _time);
        var older = library.Add(Rom(1), "older.gb");
        _time.Advance(TimeSpan.FromMinutes(1));
        var newer = library.Add(Rom(2), "newer.gb");
        Assert.Equal([newer.Sha1, older.Sha1], library.Games.Select(g => g.Sha1));

        _time.Advance(TimeSpan.FromMinutes(1));
        library.MarkPlayed(older);
        Assert.Equal([older.Sha1, newer.Sha1], library.Games.Select(g => g.Sha1));
        Assert.Equal(_time.GetUtcNow(), library.Games[0].LastPlayed);
    }

    [Fact]
    public void Saves_Live_In_The_Library_And_Survive_Removal_Unless_Asked()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "save.gb");
        var session = library.Open(game, new EmulatorOptions());
        Assert.Equal(library.SavePath(game), session.SavePath);
        Ram(session).Write(0x0000, 0x0A);
        Ram(session).Write(0xA000, 0x77);
        session.SaveIfDirty();
        Assert.True(library.HasSave(game));

        library.Remove(game, deleteSave: false);
        Assert.Empty(library.Games);
        Assert.False(File.Exists(library.RomPath(game)));
        Assert.True(library.HasSave(game));

        game = library.Add(Rom(), "save.gb"); // added again: the save is still there
        var again = library.Open(game, new EmulatorOptions());
        Ram(again).Write(0x0000, 0x0A);
        Assert.Equal(0x77, Ram(again).Read(0xA000));

        library.Remove(game, deleteSave: true);
        Assert.False(library.HasSave(game));
    }

    [Fact]
    public void The_Second_Copy_Of_A_Linked_Game_Keeps_Its_Own_Save()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "link.gb");
        var partner = library.Open(game, new EmulatorOptions(), partner: true);
        Assert.Equal(library.PartnerSavePath(game), partner.SavePath);
        Assert.EndsWith(".2.sav", partner.SavePath);
        Assert.NotEqual(library.SavePath(game), partner.SavePath);

        Ram(partner).Write(0x0000, 0x0A);
        Ram(partner).Write(0xA000, 0x55);
        partner.SaveIfDirty();
        Assert.True(File.Exists(library.PartnerSavePath(game)));
        Assert.False(library.HasSave(game));

        library.Remove(game, deleteSave: true);
        Assert.False(File.Exists(library.PartnerSavePath(game)));
    }

    [Fact]
    public void Entries_Whose_Rom_Went_Missing_Are_Dropped()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "gone.gb");
        File.Delete(library.RomPath(game));
        Assert.Empty(new GameLibrary(_root, _time).Games);
    }

    [Fact]
    public void Play_Time_Adds_Up_And_Is_Kept()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        library.AddPlayTime(game, TimeSpan.FromMinutes(20));
        library.AddPlayTime(game, TimeSpan.FromMinutes(25));
        library.AddPlayTime(game, TimeSpan.FromSeconds(-5)); // ignored

        Assert.Equal(TimeSpan.FromMinutes(45), new GameLibrary(_root, _time).Find(game.Sha1)!.PlayTime);
    }

    [Fact]
    public void Display_Names_Prefer_The_Database_Then_The_File_Then_The_Header()
    {
        var library = new GameLibrary(_root, _time);
        var plain = library.Add(Rom(1), "testrom.gb");
        Assert.Equal("Testrom", plain.DisplayName);
        Assert.Equal(GamePlatform.GameBoy, plain.Platform);

        var named = library.Add(Rom(2), "Some Game (USA).gb");
        Assert.Equal("Some Game", named.DisplayName);

        var found = library.SetInfo(plain, new CatalogEntry("Legend of Zelda, The (USA)", GamePlatform.GameBoyColor));
        Assert.Equal("The Legend of Zelda", found.DisplayName);
        Assert.Equal(GamePlatform.GameBoyColor, found.Platform);
        Assert.True(found.InfoChecked);

        var notFound = library.SetInfo(named, null);
        Assert.True(notFound.InfoChecked);
        Assert.Equal("Some Game", notFound.DisplayName);

        var cleared = library.ClearInfo(found);
        Assert.False(cleared.InfoChecked);
        Assert.Null(cleared.Name);
    }

    [Fact]
    public void Removing_A_Game_Removes_Its_Pictures()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        foreach (string path in new[] { library.CoverPath(game), library.ScreenshotPath(game) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1]);
        }
        library.Remove(game, deleteSave: false);
        Assert.False(File.Exists(library.CoverPath(game)));
        Assert.False(File.Exists(library.ScreenshotPath(game)));
    }

    [Fact]
    public void Save_States_Live_Per_Game_And_Go_With_It()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        var other = library.Add(Rom(1), "b.gb");
        string folder = library.StatesFolder(game);
        Assert.Equal(Path.Combine(_root, "states", game.Sha1), folder);
        Assert.NotEqual(folder, library.StatesFolder(other));

        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "1.state"), [1]);
        Directory.CreateDirectory(Path.GetDirectoryName(library.SavePath(game))!);
        File.WriteAllBytes(library.SavePath(game) + ".bak", [2]);
        library.Remove(game, deleteSave: false);
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(library.SavePath(game) + ".bak")); // part of the battery save, kept with it

        library.Remove(other, deleteSave: false); // no states folder: nothing to delete
        Assert.False(Directory.Exists(library.StatesFolder(other)));
    }

    [Fact]
    public void Deleting_The_Save_Deletes_Its_Backup()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        Directory.CreateDirectory(Path.GetDirectoryName(library.SavePath(game))!);
        File.WriteAllBytes(library.SavePath(game) + ".bak", [2]);
        library.Remove(game, deleteSave: true);
        Assert.False(File.Exists(library.SavePath(game) + ".bak"));
    }

    [Fact]
    public void A_Games_Skin_Is_Kept()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        Assert.Null(game.Skin);

        Assert.Equal("classic", library.SetSkin(game, "classic").Skin);
        Assert.Equal("classic", new GameLibrary(_root, _time).Find(game.Sha1)!.Skin);
        Assert.Null(library.SetSkin(game, "").Skin); // back to the console's or the global one
    }

    [Fact]
    public void A_Library_From_Before_Skins_Loads()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        string path = Path.Combine(_root, "library.json");
        var list = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        foreach (var entry in list) entry!.AsObject().Remove("Skin");
        File.WriteAllText(path, list.ToJsonString());
        Assert.DoesNotContain("Skin", File.ReadAllText(path));
        Assert.Null(new GameLibrary(_root, _time).Find(game.Sha1)!.Skin);
    }

    [Fact]
    public void Games_Keep_Their_Own_Extension_And_Console()
    {
        var factory = new EmulatorFactory(new FakeEmulatorCore());
        var library = new GameLibrary(_root, _time, factory);
        var game = library.Add(FakeEmulatorCore.Rom(), "Fake Game.gba");

        Assert.Equal(".gba", game.RomExtension);
        Assert.Equal(GamePlatform.GameBoyAdvance, game.Platform);
        Assert.Equal(Path.Combine(_root, "roms", game.Sha1 + ".gba"), library.RomPath(game));
        Assert.True(File.Exists(library.RomPath(game)));

        var reopened = new GameLibrary(_root, _time, factory);
        Assert.Equal(game, Assert.Single(reopened.Games));
        var session = reopened.Open(reopened.Games[0], new EmulatorOptions());
        Assert.Equal(ConsoleFamily.GameBoyAdvance, session.Emulator.Family);
    }

    [Fact]
    public void A_Library_From_Before_Rom_Extensions_Loads_And_Opens()
    {
        // Written as the old code did: no RomExtension, the copy at roms/<sha1>.gb, even for a color game.
        byte[] rom = TestRoms.Create(0x03, romBanks: 4, ramSizeCode: 0x02, cgbFlag: 0x80); // dual-mode: ".gbc" today
        string sha1 = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(rom));
        Directory.CreateDirectory(Path.Combine(_root, "roms"));
        File.WriteAllBytes(Path.Combine(_root, "roms", sha1 + ".gb"), rom);
        File.WriteAllText(Path.Combine(_root, "library.json"), $$"""
            [{ "Sha1": "{{sha1}}", "Title": "TESTROM", "FileName": "old.gbc", "Added": "2026-01-01T00:00:00+00:00" }]
            """);

        var library = new GameLibrary(_root, _time);
        var game = Assert.Single(library.Games);
        Assert.Null(game.RomExtension);
        Assert.Equal(Path.Combine(_root, "roms", sha1 + ".gb"), library.RomPath(game));
        var session = library.Open(game, new EmulatorOptions());
        Assert.Equal("TESTROM", session.Media.Title);
        Assert.Equal(GamePlatform.GameBoyColor, library.SetInfo(game, null).Platform); // read from the old copy
    }

    [Fact]
    public void New_Game_Boy_Games_Are_Stored_With_Their_Extension()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        Assert.Equal(".gb", game.RomExtension);
        Assert.EndsWith(game.Sha1 + ".gb", library.RomPath(game));
    }
    [Fact]
    public void A_Gba_Game_Keeps_Its_Save_In_The_Library_And_Removal_Can_Delete_It()
    {
        var library = new GameLibrary(_root, _time, Emulators.Default);
        var game = library.Add(EmulatorSessionTests.GbaSramRom(), "Advance Game.gba");
        Assert.Equal(".gba", game.RomExtension);
        Assert.Equal(Path.Combine(_root, "saves", game.Sha1 + ".sav"), library.SavePath(game));

        var session = library.Open(game, new EmulatorOptions());
        Assert.Equal(library.SavePath(game), session.SavePath);
        session.Emulator.RunFrame(); // the program writes SRAM
        session.SaveIfDirty();
        Assert.True(library.HasSave(game));
        Assert.Equal(0x8000, new FileInfo(library.SavePath(game)).Length);

        var again = library.Open(game, new EmulatorOptions());
        Assert.Equal(0x00, ((AcidBoy.GBA.GbaCartridge)again.Media).SaveChip!.Peek(0x10));

        library.Remove(game, deleteSave: true);
        Assert.False(library.HasSave(game));
        Assert.False(File.Exists(library.RomPath(game)));
    }

    private static byte[] Save(int size, byte fill)
    {
        var data = new byte[size];
        Array.Fill(data, fill);
        return data;
    }

    private static byte[] GbaRom(string saveId, string? rtcId = null)
    {
        byte[] rom = AcidBoy.Tests.GBA.GbaTestRoms.Create([AcidBoy.Tests.GBA.GbaTestRoms.ArmBranchToSelf]);
        System.Text.Encoding.ASCII.GetBytes(saveId).CopyTo(rom, 0x300);
        if (rtcId is not null) System.Text.Encoding.ASCII.GetBytes(rtcId).CopyTo(rom, 0x320);
        return rom;
    }

    private static string WriteAutoState(GameLibrary library, GameEntry game)
    {
        string path = Path.Combine(library.StatesFolder(game), "auto.state");
        Directory.CreateDirectory(library.StatesFolder(game));
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public void An_Imported_Save_Is_The_One_The_Game_Opens_With()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        library.ImportSave(game, Save(0x2000, 0x42));
        Assert.False(library.HasReplacedSave(game)); // there was none to keep

        var session = library.Open(game, new EmulatorOptions());
        Ram(session).Write(0x0000, 0x0A);
        Assert.Equal(0x42, Ram(session).Read(0xA000));
        Assert.Equal([library.SavePath(game)], Directory.GetFiles(Path.Combine(_root, "saves"))); // no temporary file
    }

    [Fact]
    public void An_Import_Keeps_The_Old_Save_And_Drops_Only_The_Auto_State()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        library.ImportSave(game, Save(0x2000, 1));
        File.WriteAllBytes(library.SavePath(game) + ".bak", [9]); // a state load's backup isn't touched
        string auto = WriteAutoState(library, game);
        string slot = Path.Combine(library.StatesFolder(game), "1.state");
        File.WriteAllBytes(slot, [4]);
        Assert.True(library.HasAutoState(game));

        library.ImportSave(game, Save(0x2000, 2));
        Assert.Equal(2, File.ReadAllBytes(library.SavePath(game))[0]);
        Assert.Equal(1, File.ReadAllBytes(library.ReplacedSavePath(game))[0]);
        Assert.Equal([9], File.ReadAllBytes(library.SavePath(game) + ".bak"));
        Assert.False(library.HasAutoState(game));
        Assert.False(File.Exists(auto));
        Assert.Equal([slot], Directory.GetFiles(library.StatesFolder(game)));

        library.RestoreReplacedSave(game);
        Assert.Equal(1, File.ReadAllBytes(library.SavePath(game))[0]);
        Assert.Equal(2, File.ReadAllBytes(library.ReplacedSavePath(game))[0]); // so it can be undone

        library.Remove(game, deleteSave: true);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "saves")));
    }

    [Fact]
    public void A_Refused_Import_Changes_Nothing()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        library.ImportSave(game, Save(0x2000, 1));
        string auto = WriteAutoState(library, game);

        foreach (int size in new[] { 0, 1, 0x1FFF, 0x2001, 0x8000 })
            Assert.Throws<InvalidDataException>(() => library.ImportSave(game, Save(size, 2)));
        Assert.Equal(1, File.ReadAllBytes(library.SavePath(game))[0]);
        Assert.False(library.HasReplacedSave(game));
        Assert.True(File.Exists(auto));

        var noBattery = library.Add(TestRoms.Create(0x01, romBanks: 2), "b.gb");
        Assert.Contains("no battery", Assert.Throws<InvalidDataException>(() => library.CheckSave(noBattery, Save(0x2000, 2))).Message);
    }

    [Fact]
    public void An_Import_That_Cannot_Be_Written_Keeps_The_Auto_State()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "a.gb");
        string auto = WriteAutoState(library, game);
        Directory.CreateDirectory(library.SavePath(game)); // a folder in the way of the save

        Assert.ThrowsAny<Exception>(() => library.ImportSave(game, Save(0x2000, 2)));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(auto));
        Assert.False(File.Exists(library.SavePath(game) + ".tmp"));
    }

    [Theory]
    [InlineData(0x03, 0x2000, 0x2000)]
    [InlineData(0x03, 0x2030, 0x2000)] // a clock's footer, on a cartridge without one
    [InlineData(0x10, 0x2000, 0x2000)]
    [InlineData(0x10, 0x202C, 0x202C)]
    [InlineData(0x10, 0x2030, 0x2030)]
    public void Game_Boy_Saves_May_Have_A_Clock_Footer(byte cartridgeType, int size, int kept)
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(TestRoms.Create(cartridgeType, romBanks: 4, ramSizeCode: 0x02), "a.gb");
        Assert.Equal(kept, library.CheckSave(game, Save(size, 0)).Length);
    }

    [Theory]
    [InlineData("SRAM_V113", null, 0x8000, 0x8000)]
    [InlineData("SRAM_V113", null, 0x10000, 0x8000)] // the whole mirrored window
    [InlineData("SRAM_V113", null, 0x20000, 0)]
    [InlineData("FLASH512_V131", null, 0x10000, 0x10000)]
    [InlineData("FLASH512_V131", null, 0x20000, 0)]
    [InlineData("FLASH1M_V103", "SIIRTC_V001", 0x20000, 0x20000)]
    [InlineData("FLASH1M_V103", "SIIRTC_V001", 0x20010, 0x20010)]
    [InlineData("FLASH1M_V103", null, 0x20010, 0x20000)]
    [InlineData("FLASH1M_V103", null, 0x10000, 0)]
    [InlineData("EEPROM_V124", null, 0x200, 0x200)]
    [InlineData("EEPROM_V124", null, 0x210, 0x200)] // must not turn the chip into an 8 KB one
    [InlineData("EEPROM_V124", null, 0x2000, 0x2000)]
    [InlineData("EEPROM_V124", null, 0x1000, 0)]
    public void Gba_Saves_Must_Fit_The_Save_Chip(string saveId, string? rtcId, int size, int kept)
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(GbaRom(saveId, rtcId), "a.gba");
        if (kept == 0) Assert.Throws<InvalidDataException>(() => library.ImportSave(game, Save(size, 0)));
        else
        {
            library.ImportSave(game, Save(size, 0));
            Assert.Equal(kept, new FileInfo(library.SavePath(game)).Length);
            library.Open(game, new EmulatorOptions());
        }
    }

    [Fact]
    public void An_Exported_Save_Is_The_File_And_Takes_The_Roms_Name()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(EmulatorSessionTests.GbaSramRom(), "Advance: Game (USA).gba");
        string path = Path.Combine(_root, "out.sav");
        Assert.ThrowsAny<IOException>(() => library.ExportSave(game, path)); // no save yet

        byte[] save = Save(0x8000, 0x5A);
        library.ImportSave(game, save);
        library.ExportSave(game, path);
        Assert.Equal(save, File.ReadAllBytes(path));
        Assert.Equal("Advance Game (USA).sav", GameLibrary.SaveFileName(game));
    }
}

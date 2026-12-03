using AcidBoy.Core;

namespace AcidBoy.Tests.Desktop;

public sealed class GameLibraryTests : IDisposable
{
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
        Assert.Throws<InvalidDataException>(() => library.Add(new byte[100], "tiny.gb"));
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
        var session = library.Open(game, new GameBoyOptions());
        Assert.Equal(library.SavePath(game), session.SavePath);
        session.Cartridge.Write(0x0000, 0x0A);
        session.Cartridge.Write(0xA000, 0x77);
        session.SaveIfDirty();
        Assert.True(library.HasSave(game));

        library.Remove(game, deleteSave: false);
        Assert.Empty(library.Games);
        Assert.False(File.Exists(library.RomPath(game)));
        Assert.True(library.HasSave(game));

        game = library.Add(Rom(), "save.gb"); // added again: the save is still there
        var again = library.Open(game, new GameBoyOptions());
        again.Cartridge.Write(0x0000, 0x0A);
        Assert.Equal(0x77, again.Cartridge.Read(0xA000));

        library.Remove(game, deleteSave: true);
        Assert.False(library.HasSave(game));
    }

    [Fact]
    public void Entries_Whose_Rom_Went_Missing_Are_Dropped()
    {
        var library = new GameLibrary(_root, _time);
        var game = library.Add(Rom(), "gone.gb");
        File.Delete(library.RomPath(game));
        Assert.Empty(new GameLibrary(_root, _time).Games);
    }
}

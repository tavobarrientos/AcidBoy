using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;

namespace AcidBoy.Tests.Client;

public sealed class EmulatorSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-session-" + Guid.NewGuid().ToString("N"));

    public EmulatorSessionTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static byte[] BatteryRom() => TestRoms.Create(0x03, romBanks: 4, ramSizeCode: 0x02); // MBC1+RAM+BATTERY

    private static Cartridge Cart(EmulatorSession session) => (Cartridge)session.Media;

    private static void WriteRam(EmulatorSession session, byte value)
    {
        Cart(session).Write(0x0000, 0x0A); // enable RAM
        Cart(session).Write(0xA010, value);
    }

    private static byte ReadRam(EmulatorSession session)
    {
        Cart(session).Write(0x0000, 0x0A);
        return Cart(session).Read(0xA010);
    }

    [Fact]
    public void A_File_Session_Saves_Next_To_The_Rom()
    {
        string romPath = Path.Combine(_folder, "game.gb");
        File.WriteAllBytes(romPath, BatteryRom());

        var session = new EmulatorSession(romPath, new EmulatorOptions());
        Assert.Equal(romPath, session.RomPath);
        Assert.Equal(Path.Combine(_folder, "game.sav"), session.SavePath);
        Assert.Equal(Path.Combine(_folder, "game.2.sav"), new EmulatorSession(romPath, new EmulatorOptions(), ".2.sav").SavePath);

        WriteRam(session, 0x42);
        session.SaveIfDirty();
        Assert.True(File.Exists(session.SavePath));
        Assert.False(session.Media.SaveDirty);

        var reloaded = new EmulatorSession(romPath, new EmulatorOptions());
        Assert.Equal(0x42, ReadRam(reloaded));
    }

    [Fact]
    public void A_Memory_Session_Saves_Where_It_Is_Told_And_Creates_The_Folder()
    {
        byte[] rom = BatteryRom();
        string savePath = Path.Combine(_folder, "saves", "abc.sav");

        var session = new EmulatorSession(rom, savePath, new EmulatorOptions());
        Assert.Null(session.RomPath);
        Assert.Equal("TESTROM", session.DisplayName);
        Assert.Equal(System.Security.Cryptography.SHA1.HashData(rom), session.RomSha1);

        session.SaveIfDirty(); // nothing written yet
        Assert.False(File.Exists(savePath));

        WriteRam(session, 0x99);
        session.SaveIfDirty();
        Assert.True(File.Exists(savePath));

        var reloaded = new EmulatorSession(rom, savePath, new EmulatorOptions());
        Assert.Equal(0x99, ReadRam(reloaded));
    }

    [Fact]
    public void Both_Constructors_Identify_The_Same_Rom()
    {
        byte[] rom = BatteryRom();
        string romPath = Path.Combine(_folder, "same.gb");
        File.WriteAllBytes(romPath, rom);
        Assert.Equal(new EmulatorSession(romPath, new EmulatorOptions()).RomSha1,
            new EmulatorSession(rom, Path.Combine(_folder, "x.sav"), new EmulatorOptions()).RomSha1);
    }

    [Fact]
    public void A_Session_Loads_Through_The_Factory()
    {
        var session = new EmulatorSession(BatteryRom(), Path.Combine(_folder, "f.sav"), new EmulatorOptions());
        Assert.IsType<GameBoyCore>(session.Core);
        Assert.Same(session.Media, session.Emulator.Media);
        Assert.Equal("TESTROM", session.Media.Title);

        var none = new EmulatorFactory();
        Assert.Throws<NotSupportedException>(() => new EmulatorSession(BatteryRom(), Path.Combine(_folder, "g.sav"), new EmulatorOptions(), none));
    }

    [Fact]
    public void Reset_Makes_A_New_Console_And_Keeps_The_Battery_Ram()
    {
        var session = new EmulatorSession(BatteryRom(), Path.Combine(_folder, "reset.sav"), new EmulatorOptions());
        WriteRam(session, 0x5A);
        var before = session.Emulator;
        var media = session.Media;

        session.Reset();
        Assert.NotSame(before, session.Emulator);
        Assert.Same(media, session.Media);
        Assert.Equal(0x5A, ReadRam(session));

        session.Reset(new EmulatorOptions { Model = "cgb" }); // new options: still the same cartridge
        Assert.Same(HardwareModel.Cgb, ((GameBoy)session.Emulator).Model);
        Assert.Equal(0x5A, ReadRam(session));
        Assert.False(File.Exists(session.SavePath)); // a reset doesn't save by itself
    }

    // TEMP(facade): remove with the GameBoyOptions members once the desktop and mobile apps use EmulatorOptions.
    [Fact]
    public void Game_Boy_Options_Keep_Their_Model_Across_Resets()
    {
        var session = new EmulatorSession(BatteryRom(), Path.Combine(_folder, "gb.sav"), new GameBoyOptions { Model = HardwareModel.Cgb });
        Assert.Same(HardwareModel.Cgb, session.GameBoy.Model);
        session.Reset();
        Assert.Same(HardwareModel.Cgb, session.GameBoy.Model);
        session.Reset(new GameBoyOptions { Model = HardwareModel.Sgb });
        Assert.Same(HardwareModel.Sgb, session.GameBoy.Model);
        Assert.Same(session.Media, session.Cartridge);
    }
}

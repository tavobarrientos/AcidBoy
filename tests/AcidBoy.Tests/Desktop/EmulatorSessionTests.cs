using AcidBoy.Core;

namespace AcidBoy.Tests.Desktop;

public sealed class EmulatorSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-session-" + Guid.NewGuid().ToString("N"));

    public EmulatorSessionTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static byte[] BatteryRom() => TestRoms.Create(0x03, romBanks: 4, ramSizeCode: 0x02); // MBC1+RAM+BATTERY

    private static void WriteRam(EmulatorSession session, byte value)
    {
        session.Cartridge.Write(0x0000, 0x0A); // enable RAM
        session.Cartridge.Write(0xA010, value);
    }

    [Fact]
    public void A_File_Session_Saves_Next_To_The_Rom()
    {
        string romPath = Path.Combine(_folder, "game.gb");
        File.WriteAllBytes(romPath, BatteryRom());

        var session = new EmulatorSession(romPath, new GameBoyOptions());
        Assert.Equal(romPath, session.RomPath);
        Assert.Equal(Path.Combine(_folder, "game.sav"), session.SavePath);
        Assert.Equal(Path.Combine(_folder, "game.2.sav"), new EmulatorSession(romPath, new GameBoyOptions(), ".2.sav").SavePath);

        WriteRam(session, 0x42);
        session.SaveIfDirty();
        Assert.True(File.Exists(session.SavePath));
        Assert.False(session.Cartridge.RamDirty);

        var reloaded = new EmulatorSession(romPath, new GameBoyOptions());
        reloaded.Cartridge.Write(0x0000, 0x0A);
        Assert.Equal(0x42, reloaded.Cartridge.Read(0xA010));
    }

    [Fact]
    public void A_Memory_Session_Saves_Where_It_Is_Told_And_Creates_The_Folder()
    {
        byte[] rom = BatteryRom();
        string savePath = Path.Combine(_folder, "saves", "abc.sav");

        var session = new EmulatorSession(rom, savePath, new GameBoyOptions());
        Assert.Null(session.RomPath);
        Assert.Equal("TESTROM", session.DisplayName);
        Assert.Equal(System.Security.Cryptography.SHA1.HashData(rom), session.RomSha1);

        session.SaveIfDirty(); // nothing written yet
        Assert.False(File.Exists(savePath));

        WriteRam(session, 0x99);
        session.SaveIfDirty();
        Assert.True(File.Exists(savePath));

        var reloaded = new EmulatorSession(rom, savePath, new GameBoyOptions());
        reloaded.Cartridge.Write(0x0000, 0x0A);
        Assert.Equal(0x99, reloaded.Cartridge.Read(0xA010));
    }

    [Fact]
    public void Both_Constructors_Identify_The_Same_Rom()
    {
        byte[] rom = BatteryRom();
        string romPath = Path.Combine(_folder, "same.gb");
        File.WriteAllBytes(romPath, rom);
        Assert.Equal(new EmulatorSession(romPath, new GameBoyOptions()).RomSha1,
            new EmulatorSession(rom, Path.Combine(_folder, "x.sav"), new GameBoyOptions()).RomSha1);
    }
}

using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GBA;
using AcidBoy.Tests.GBA;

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
    /// <summary>
    /// A GBA ROM with an SRAM ID string whose program adds 1 to the SRAM byte at 0x10 and stops: a fresh SRAM (0xFF)
    /// becomes 0x00, and a save loaded before the first frame becomes 0x01.
    /// </summary>
    internal static byte[] GbaSramRom()
    {
        var rom = GbaTestRoms.Create(
        [
            ArmAsm.Mov(0, 0x0E000000),
            ArmAsm.Ldrb(1, 0, 0x10),
            ArmAsm.Add(1, 1, ArmAsm.Imm(1)),
            ArmAsm.Strb(1, 0, 0x10),
            GbaTestRoms.ArmBranchToSelf,
        ]);
        "SRAM_V113"u8.CopyTo(rom.AsSpan(0x300));
        return rom;
    }

    private static byte GbaSram(EmulatorSession session, uint address) =>
        ((GbaCartridge)session.Media).SaveChip!.Peek(address);

    [Fact]
    public void A_Gba_Session_Writes_Its_Save_Next_To_The_Rom_And_Loads_It_Before_The_First_Frame()
    {
        string romPath = Path.Combine(_folder, "game.gba");
        File.WriteAllBytes(romPath, GbaSramRom());

        var session = new EmulatorSession(romPath, new EmulatorOptions(), factory: Emulators.Default);
        Assert.Equal(Path.Combine(_folder, "game.sav"), session.SavePath);
        Assert.True(session.Media.HasBattery);
        session.SaveIfDirty();
        Assert.False(File.Exists(session.SavePath)); // nothing written yet

        session.Emulator.RunFrame();
        Assert.Equal(0x00, GbaSram(session, 0x10));
        Assert.True(session.Media.SaveDirty);
        session.SaveIfDirty();
        Assert.False(session.Media.SaveDirty);
        byte[] file = File.ReadAllBytes(session.SavePath);
        Assert.Equal(0x8000, file.Length);
        Assert.Equal(0x00, file[0x10]);

        var reloaded = new EmulatorSession(romPath, new EmulatorOptions(), factory: Emulators.Default);
        Assert.Equal(0x00, GbaSram(reloaded, 0x10));
        reloaded.Emulator.RunFrame();
        Assert.Equal(0x01, GbaSram(reloaded, 0x10));
        reloaded.SaveIfDirty();
        Assert.Equal(0x01, File.ReadAllBytes(session.SavePath)[0x10]);
    }

    [Fact]
    public void A_Gba_Eeprom_Of_Unknown_Size_Writes_No_File_Even_When_Forced()
    {
        var rom = GbaTestRoms.Create();
        "EEPROM_V124"u8.CopyTo(rom.AsSpan(0x300));
        string savePath = Path.Combine(_folder, "eeprom.sav");

        var session = new EmulatorSession(rom, savePath, new EmulatorOptions(), Emulators.Default);
        Assert.True(session.Media.HasBattery);
        session.SaveIfDirty(force: true);
        Assert.False(File.Exists(savePath));

        File.WriteAllBytes(savePath, new byte[Eeprom512]);
        var reloaded = new EmulatorSession(rom, savePath, new EmulatorOptions(), Emulators.Default);
        reloaded.SaveIfDirty(force: true);
        Assert.Equal(Eeprom512, new FileInfo(savePath).Length); // a 512-byte save stays 512 bytes
    }

    [Fact]
    public void A_Gba_Cartridge_Clock_Survives_Reset_And_A_New_Session()
    {
        var rom = GbaTestRoms.Create();
        "SIIRTC_V001"u8.CopyTo(rom.AsSpan(0x300)); // a clock, no save chip
        string savePath = Path.Combine(_folder, "clock.sav");
        var session = new EmulatorSession(rom, savePath, new EmulatorOptions(), Emulators.Default);
        Assert.True(session.Media.HasBattery);
        var set = new DateTime(2001, 6, 15, 12, 0, 0);
        ((GbaCartridge)session.Media).Clock!.Set(set);

        session.Reset();
        AssertClose(set, ((GameBoyAdvance)session.Emulator).Rtc!.Now);

        Assert.True(session.Media.SaveDirty);
        session.SaveIfDirty();
        Assert.Equal(16, new FileInfo(savePath).Length); // mGBA's RTC footer alone

        var reloaded = new EmulatorSession(rom, savePath, new EmulatorOptions(), Emulators.Default);
        AssertClose(set, ((GameBoyAdvance)reloaded.Emulator).Rtc!.Now);

        static void AssertClose(DateTime expected, DateTime actual) =>
            Assert.InRange(actual, expected.AddSeconds(-2), expected.AddSeconds(30)); // the real clock moves on; whole seconds saved
    }

    private const int Eeprom512 = 0x200;

    [Fact]
    public void A_Copy_Has_A_Cartridge_Of_Its_Own_And_Writes_No_File()
    {
        string romPath = Path.Combine(_folder, "game.gb");
        File.WriteAllBytes(romPath, BatteryRom());
        var session = new EmulatorSession(romPath, new EmulatorOptions());
        WriteRam(session, 0x42);

        IEmulator copy = session.CreateCopy();
        Assert.NotSame(session.Emulator, copy);
        var copyCart = ((GameBoy)copy).Cartridge;
        Assert.NotSame(session.Media, copyCart);
        copyCart.Write(0x0000, 0x0A);
        Assert.NotEqual(0x42, copyCart.Read(0xA010)); // the copy doesn't share the session's battery RAM
        copyCart.Write(0xA010, 0x99);
        Assert.Equal(0x42, ReadRam(session));         // nor does the session see the copy's

        Assert.Equal(["game.gb"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }
}

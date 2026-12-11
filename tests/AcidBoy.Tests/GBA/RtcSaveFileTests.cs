using System.Buffers.Binary;
using System.Text;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.GBA.Saves;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// The cartridge clock's battery: it outlives a reset and travels in the .sav as mGBA's RTC footer,
/// <c>struct GBASavedataRTCBuffer { uint8_t time[7]; uint8_t control; uint64_t lastLatch; }</c> after the chip's data.
/// </summary>
public class RtcSaveFileTests
{
    private const Access N = Access.NonSequential;

    /// <summary>A host clock in a fixed UTC-5 zone, so local and UTC times differ.</summary>
    private sealed class FakeTime(DateTimeOffset now, TimeSpan zone) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("Test", zone, "Test", "Test");
    }

    private static readonly TimeSpan Zone = TimeSpan.FromHours(-5);

    // 2026-01-10 08:00:00 local (13:00:00 UTC).
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 1, 10, 13, 0, 0, TimeSpan.Zero), Zone);

    /// <summary>A ROM with Seiko's clock library ID and, unless null, a backup ID.</summary>
    private static byte[] Rom(string? saveId, bool clock = true)
    {
        var rom = CartridgeTests.Rom(0x2000);
        if (clock) Encoding.ASCII.GetBytes("SIIRTC_V001").CopyTo(rom, 0x1000);
        if (saveId is not null) Encoding.ASCII.GetBytes(saveId).CopyTo(rom, 0x1100);
        return rom;
    }

    private GbaCartridge Cartridge(string? saveId = "SRAM_V113") => GbaCartridge.Load(Rom(saveId), _time);

    // Thursday 2026-03-05, 14:07:09 in the game.
    private static readonly DateTime GameTime = new(2026, 3, 5, 14, 7, 9);

    private static byte[] Footer(ReadOnlySpan<byte> save) => save[^RtcClock.FooterLength..].ToArray();

    [Fact]
    public void The_Footer_Holds_The_Bcd_Time_The_Control_Register_And_The_Host_Time_In_Unix_Seconds()
    {
        var cartridge = Cartridge();
        cartridge.Clock!.Set(GameTime);

        byte[] save = cartridge.ExportSaveData();

        Assert.Equal(Sram.Size + 16, save.Length);
        // The hour is 0-23 without the PM flag, as mGBA reads it.
        Assert.Equal(new byte[] { 0x26, 0x03, 0x05, 0x04, 0x14, 0x07, 0x09, 0x40 }, Footer(save)[..8]);
        Assert.Equal(_time.Now.ToUnixTimeSeconds(), BinaryPrimitives.ReadInt64LittleEndian(Footer(save).AsSpan(8)));
    }

    [Fact]
    public void A_Save_Brings_The_Clock_Back_Moved_On_By_The_Time_The_Game_Was_Closed()
    {
        var cartridge = Cartridge();
        cartridge.Clock!.Set(GameTime);
        cartridge.Clock.Control = 0x00; // 12-hour mode
        cartridge.SaveChip!.Write(0x10, 0x5A);
        byte[] save = cartridge.ExportSaveData();

        _time.Now = _time.Now.AddHours(3).AddSeconds(20);
        var reloaded = Cartridge();
        reloaded.ImportSaveData(save);

        Assert.Equal(GameTime.AddHours(3).AddSeconds(20), reloaded.Clock!.Now);
        Assert.Equal(0x00, reloaded.Clock.Control);
        Assert.Equal(0x5A, reloaded.SaveChip!.Peek(0x10));
        Assert.False(reloaded.SaveDirty);
        Assert.Equal(save.Length, reloaded.ExportSaveData().Length);
    }

    [Fact]
    public void An_Mgba_Footer_Made_By_Hand_Sets_The_Clock()
    {
        // From the documented layout: 2026-03-05 (Thursday) 14:07:09, control 0x40, then lastLatch, the host's
        // Unix time when it was taken: an hour and a half before now.
        long lastLatch = _time.Now.ToUnixTimeSeconds() - 5400;
        byte[] save = new byte[Sram.Size + 16];
        save[0] = 0x11;
        byte[] footer = [0x26, 0x03, 0x05, 0x04, 0x14, 0x07, 0x09, 0x40, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(8), lastLatch);
        footer.CopyTo(save, Sram.Size);

        var cartridge = Cartridge();
        cartridge.ImportSaveData(save);

        Assert.Equal(GameTime.AddMinutes(90), cartridge.Clock!.Now);
        Assert.Equal(0x40, cartridge.Clock.Control);
        Assert.Equal(0x11, cartridge.SaveChip!.Peek(0));
    }

    [Fact]
    public void A_Control_Byte_Of_1_From_Older_FlashGBX_Dumps_Is_Ignored()
    {
        var cartridge = Cartridge(saveId: null);
        byte[] footer = [0x26, 0x03, 0x05, 0x04, 0x14, 0x07, 0x09, 0x01, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(8), _time.Now.ToUnixTimeSeconds());

        cartridge.ImportSaveData(footer);

        Assert.Equal(Rtc.PowerOnControl, cartridge.Clock!.Control);
        Assert.Equal(GameTime, cartridge.Clock.Now);
    }

    [Fact]
    public void A_Save_Without_A_Footer_Leaves_The_Clock_At_The_Host_Time()
    {
        var cartridge = Cartridge();
        byte[] save = new byte[Sram.Size];
        save[3] = 0x77;

        cartridge.ImportSaveData(save);

        Assert.Equal(TimeSpan.Zero, cartridge.Clock!.Offset);
        Assert.Equal(_time.GetLocalNow().DateTime, cartridge.Clock.Now);
        Assert.Equal(0x77, cartridge.SaveChip!.Peek(3));
    }

    [Theory]
    [InlineData("SRAM_V113", Sram.Size)]
    [InlineData("FLASH512_V131", 0x10000)]
    [InlineData("FLASH1M_V103", 0x20000)]
    public void A_Chip_Save_With_A_Footer_Round_Trips(string id, int size)
    {
        var cartridge = Cartridge(id);
        byte[] image = new byte[size];
        image[size - 1] = 0x3C;
        cartridge.ImportSaveData(image);
        cartridge.Clock!.Set(GameTime);
        byte[] save = cartridge.ExportSaveData();
        Assert.Equal(size + 16, save.Length);

        _time.Now = _time.Now.AddMinutes(7);
        var reloaded = Cartridge(id);
        reloaded.ImportSaveData(save);

        Assert.Equal(save[..size], reloaded.ExportSaveData()[..size]);
        Assert.Equal(0x3C, save[size - 1]);
        Assert.Equal(GameTime.AddMinutes(7), reloaded.Clock!.Now);
    }

    [Theory]
    [InlineData(Eeprom.SmallSize, 6)]
    [InlineData(Eeprom.LargeSize, 14)]
    public void An_Eeprom_Save_With_A_Footer_Gives_The_Chip_Only_Its_Own_Bytes(int size, int addressBits)
    {
        var source = Cartridge("EEPROM_V124");
        source.ImportSaveData(new byte[size]);
        source.Clock!.Set(GameTime);
        byte[] save = source.ExportSaveData();
        Assert.Equal(size + 16, save.Length);

        var cartridge = Cartridge("EEPROM_V124");
        cartridge.ImportSaveData(save);

        var eeprom = (Eeprom)cartridge.SaveChip!;
        Assert.Equal(addressBits, eeprom.AddressBits);
        Assert.Equal(size + 16, cartridge.ExportSaveData().Length);
        Assert.Equal(GameTime, cartridge.Clock!.Now);
    }

    [Fact]
    public void An_Eeprom_Of_Unknown_Size_Saves_Only_The_Footer_And_Stays_Unknown()
    {
        var cartridge = Cartridge("EEPROM_V124");
        cartridge.Clock!.Set(GameTime);

        byte[] save = cartridge.ExportSaveData();
        Assert.Equal(16, save.Length);

        var reloaded = Cartridge("EEPROM_V124");
        reloaded.ImportSaveData(save);
        Assert.Equal(0, ((Eeprom)reloaded.SaveChip!).AddressBits);
        Assert.Equal(GameTime, reloaded.Clock!.Now);
    }

    [Fact]
    public void A_Clock_Without_A_Save_Chip_Still_Has_A_Battery_And_A_Footer_Only_Save()
    {
        var cartridge = Cartridge(saveId: null);
        Assert.Null(cartridge.SaveChip);
        Assert.True(cartridge.HasBattery);
        cartridge.Clock!.Set(GameTime);

        byte[] save = cartridge.ExportSaveData();
        Assert.Equal(16, save.Length);

        _time.Now = _time.Now.AddDays(2);
        var reloaded = Cartridge(saveId: null);
        reloaded.ImportSaveData(save);
        Assert.Equal(GameTime.AddDays(2), reloaded.Clock!.Now);
    }

    [Fact]
    public void A_Game_Without_A_Clock_Saves_Only_The_Chip()
    {
        var cartridge = GbaCartridge.Load(Rom("SRAM_V113", clock: false), _time);
        Assert.Null(cartridge.Clock);
        Assert.Equal(Sram.Size, cartridge.ExportSaveData().Length);
    }

    [Fact]
    public void The_Clock_Survives_A_New_Console_From_The_Same_Cartridge()
    {
        var cartridge = Cartridge();
        var gba = new GameBoyAdvance(cartridge, new EmulatorOptions());
        SetClockThroughThePort(gba);
        DateTime set = gba.Rtc!.Now;
        Assert.Equal(new DateTime(2001, 12, 31, 23, 59, 50), set);

        _time.Now = _time.Now.AddSeconds(5);
        var reset = new GameBoyAdvance(cartridge, new EmulatorOptions());

        Assert.Equal(set.AddSeconds(5), reset.Rtc!.Now);
        Assert.Equal(0x40, reset.Rtc.Control);
    }

    [Fact]
    public void A_Game_Setting_The_Clock_Marks_The_Save_Dirty()
    {
        var cartridge = Cartridge();
        var gba = new GameBoyAdvance(cartridge, new EmulatorOptions());
        SetClockThroughThePort(gba);
        cartridge.SaveDirty = false;

        SetClockThroughThePort(gba, onlyTheTime: true);

        Assert.True(cartridge.SaveDirty);
        Assert.True(cartridge.Clock!.Dirty);
        Assert.False(cartridge.SaveChip!.Dirty);
        cartridge.SaveDirty = false;
        Assert.False(cartridge.Clock.Dirty);
    }

    [Fact]
    public void A_Version_1_Clock_Chunk_Still_Loads()
    {
        var rtc = new Rtc(new RtcClock(_time));
        var writer = new StateWriter();
        writer.BeginChunk("RTC ", 1);
        writer.Write(new byte[7]); // buffer
        writer.Write(0); // phase: idle
        writer.Write(false); // SCK
        writer.Write(false); // CS
        writer.Write(0); // bit
        writer.Write(0); // shift
        writer.Write(0); // register
        writer.Write(0); // index
        writer.Write(0); // length
        writer.Write(0); // output
        writer.Write(TimeSpan.FromHours(-2).Ticks); // the game's offset
        writer.Write((byte)0x42); // control
        writer.EndChunk();

        rtc.LoadState(new StateReader(writer.ToArray()));

        Assert.Equal(_time.GetLocalNow().DateTime.AddHours(-2), rtc.Now);
        Assert.Equal(0x42, rtc.Control);
        Assert.False(rtc.InTransfer);
    }

    /// <summary>Resets the chip, sets 24-hour mode and writes 2001-12-31 23:59:50 through the GPIO port, as a game does.</summary>
    private static void SetClockThroughThePort(GameBoyAdvance gba, bool onlyTheTime = false)
    {
        const uint Data = 0x080000C4, Direction = 0x080000C6, Control = 0x080000C8;
        const int Sck = 1, Cs = 4;
        void Pins(int value) => gba.Bus.Write16(Data, (ushort)value, N);
        void Command(byte command, params byte[] bytes)
        {
            gba.Bus.Write16(Control, 1, N);
            Pins(Sck);
            Pins(Sck | Cs);
            gba.Bus.Write16(Direction, 7, N);
            for (int i = 7; i >= 0; i--) // Seiko's MSB-first command
            {
                int bit = (command >> i & 1) << 1;
                Pins(bit | Cs);
                Pins(bit | Cs | Sck);
            }
            foreach (byte value in bytes)
                for (int i = 0; i < 8; i++)
                {
                    int bit = (value >> i & 1) << 1;
                    Pins(bit | Cs);
                    Pins(bit | Cs | Sck);
                }
            Pins(Sck);
            Pins(Sck);
        }
        if (!onlyTheTime)
        {
            Command(0x60); // reset
            Command(0x62, 0x40); // control: 24-hour mode
            Command(0x64, 0x01, 0x12, 0x31, 0x00, 0x23, 0x59, 0x50); // date and time
        }
        else Command(0x66, 0x08, 0x30, 0x00); // time: 08:30:00
    }
}


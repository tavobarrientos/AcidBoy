using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// The Seiko RTC on the GPIO port, driven through the bus addresses the way games drive it: commands shifted out
/// MSB first as 0x60-0x67 (Seiko's convention), data bytes LSB first, SIO sampled after SCK goes high.
/// </summary>
public class RtcTests
{
    private const Access N = Access.NonSequential;
    private const uint Data = 0x080000C4, Direction = 0x080000C6, Control = 0x080000C8;
    private const int Sck = 1, Sio = 2, Cs = 4;

    // Seiko's MSB-first command values (GBATEK "DS Real-Time Clock", the "Rev" column), plus 1 to read.
    private const byte CmdReset = 0x60, CmdControl = 0x62, CmdDateTime = 0x64, CmdTime = 0x66, CmdAlarm = 0x68;
    private const byte Read = 1;

    /// <summary>A clock in UTC, so <see cref="TimeProvider.GetLocalNow"/> doesn't depend on the machine's time zone.</summary>
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    // Thursday 2026-03-05, 14:07:09.
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero));
    private readonly Rtc _rtc;
    private readonly GbaBus _bus;

    public RtcTests()
    {
        _rtc = new Rtc(_time);
        var io = new IoRegisters();
        var interrupts = new InterruptController();
        interrupts.Attach(io);
        _bus = new GbaBus(new Scheduler(), io, interrupts, CartridgeTests.Rom(), new byte[GbaBus.BiosSize]) { Gpio = new Gpio(_rtc) };
        _bus.Write16(Control, 1, N);
    }

    private void Pins(int value) => _bus.Write16(Data, (ushort)value, N);

    private void Begin(byte command)
    {
        Pins(Sck);
        Pins(Sck | Cs);
        _bus.Write16(Direction, 7, N);
        for (int i = 7; i >= 0; i--)
        {
            int bit = (command >> i & 1) << 1;
            Pins(bit | Cs);
            Pins(bit | Cs); // games repeat writes as a delay
            Pins(bit | Cs | Sck);
        }
    }

    private void End()
    {
        Pins(Sck);
        Pins(Sck);
    }

    private byte[] ReadCommand(byte command, int length)
    {
        Begin((byte)(command | Read));
        _bus.Write16(Direction, 5, N); // SIO is an input now
        var bytes = new byte[length];
        for (int b = 0; b < length; b++)
        {
            int value = 0;
            for (int i = 0; i < 8; i++)
            {
                Pins(Cs);
                Pins(Cs | Sck);
                int bit = (_bus.Read16(Data, N) & Sio) >> 1;
                value = value >> 1 | bit << 7;
            }
            bytes[b] = (byte)value;
        }
        End();
        return bytes;
    }

    private void WriteCommand(byte command, params byte[] bytes)
    {
        Begin(command);
        foreach (byte value in bytes)
            for (int i = 0; i < 8; i++)
            {
                int bit = (value >> i & 1) << 1;
                Pins(bit | Cs);
                Pins(bit | Cs | Sck);
            }
        End();
    }

    private byte ReadControl() => ReadCommand(CmdControl, 1)[0];

    [Fact]
    public void The_Chip_Starts_Healthy_In_24_Hour_Mode() => Assert.Equal(0x40, ReadControl());

    [Fact]
    public void The_Power_Off_Flag_Clears_When_Read()
    {
        _rtc.Control = 0x82; // as after a battery failure
        Assert.Equal(0x82, ReadControl());
        Assert.Equal(0x02, ReadControl());
    }

    [Fact]
    public void Reset_Clears_The_Control_Register()
    {
        WriteCommand(CmdReset);
        Assert.Equal(0x00, ReadControl());
    }

    [Fact]
    public void A_Reset_Read_Also_Resets()
    {
        ReadCommand(CmdReset, 0);
        Assert.Equal(0x00, ReadControl());
    }

    [Fact]
    public void Control_Writes_Keep_The_Writable_Bits_And_The_Power_Flag()
    {
        _rtc.Control = 0x80;
        WriteCommand(CmdControl, 0xFF);
        Assert.Equal(0x80 | 0x6A, ReadControl());

        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        Assert.Equal(0x40, ReadControl());
        Assert.Equal(0x40, _rtc.Control);
    }

    [Fact]
    public void Date_And_Time_Read_In_Bcd_In_24_Hour_Mode()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);

        // 2026-03-05, Thursday (4), 14:07:09; the hour has the read-only PM flag.
        Assert.Equal([0x26, 0x03, 0x05, 0x04, 0x80 | 0x14, 0x07, 0x09], ReadCommand(CmdDateTime, 7));
        Assert.Equal([0x80 | 0x14, 0x07, 0x09], ReadCommand(CmdTime, 3));
    }

    [Fact]
    public void Hours_Read_From_0_To_11_With_The_Pm_Flag_In_12_Hour_Mode()
    {
        WriteCommand(CmdReset);
        Assert.Equal([0x80 | 0x02, 0x07, 0x09], ReadCommand(CmdTime, 3));

        _time.Now = new DateTimeOffset(2026, 3, 5, 0, 30, 0, TimeSpan.Zero);
        Assert.Equal([0x00, 0x30, 0x00], ReadCommand(CmdTime, 3)); // midnight is 0, AM
        _time.Now = new DateTimeOffset(2026, 3, 5, 12, 0, 59, TimeSpan.Zero);
        Assert.Equal([0x80, 0x00, 0x59], ReadCommand(CmdTime, 3)); // noon is 0, PM
    }

    [Fact]
    public void The_Clock_Follows_The_Time_Provider()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        _time.Now = _time.Now.AddDays(300).AddHours(1); // 2026-12-30, Wednesday, 15:07:09

        Assert.Equal([0x26, 0x12, 0x30, 0x03, 0x80 | 0x15, 0x07, 0x09], ReadCommand(CmdDateTime, 7));
    }

    [Fact]
    public void Setting_The_Date_And_Time_Keeps_An_Offset_From_The_Host_Clock()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        WriteCommand(CmdDateTime, 0x01, 0x12, 0x31, 0x00, 0x23, 0x59, 0x50); // 2001-12-31 23:59:50

        Assert.Equal([0x01, 0x12, 0x31, 0x01, 0x80 | 0x23, 0x59, 0x50], ReadCommand(CmdDateTime, 7));

        _time.Now = _time.Now.AddSeconds(15);
        Assert.Equal([0x02, 0x01, 0x01, 0x02, 0x00, 0x00, 0x05], ReadCommand(CmdDateTime, 7));
    }

    [Fact]
    public void Setting_The_Time_Keeps_The_Date()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        WriteCommand(CmdTime, 0x08, 0x15, 0x00);

        Assert.Equal([0x26, 0x03, 0x05, 0x04, 0x08, 0x15, 0x00], ReadCommand(CmdDateTime, 7));
    }

    [Fact]
    public void A_12_Hour_Write_Uses_The_Pm_Flag()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdTime, 0x80 | 0x03, 0x00, 0x00); // 3 PM
        Assert.Equal(15, _rtc.Now.Hour);
    }

    [Theory]
    [InlineData(new byte[] { 0x1A, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00 })] // year digit 0xA
    [InlineData(new byte[] { 0x01, 0x13, 0x01, 0x00, 0x00, 0x00, 0x00 })] // month 13
    [InlineData(new byte[] { 0x01, 0x02, 0x30, 0x00, 0x00, 0x00, 0x00 })] // February 30
    [InlineData(new byte[] { 0x01, 0x01, 0x01, 0x00, 0x24, 0x00, 0x00 })] // hour 24
    [InlineData(new byte[] { 0x01, 0x01, 0x01, 0x00, 0x00, 0x5F, 0x00 })] // minute digit 0xF
    public void Invalid_Dates_Are_Ignored(byte[] bytes)
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        var before = _rtc.Now;

        WriteCommand(CmdDateTime, bytes);
        Assert.Equal(before, _rtc.Now);
    }

    [Fact]
    public void Reset_Goes_Back_To_The_Host_Clock()
    {
        WriteCommand(CmdControl, 0x40);
        WriteCommand(CmdDateTime, 0x05, 0x05, 0x05, 0x00, 0x05, 0x05, 0x05);
        WriteCommand(CmdReset);

        Assert.Equal(_time.Now.DateTime, _rtc.Now);
    }

    [Fact]
    public void Alarm_Writes_Are_Accepted_And_Unused_Registers_Read_FF()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        WriteCommand(CmdAlarm, 0x12);

        Assert.Equal([0xFF, 0xFF], ReadCommand(CmdAlarm, 2));
        Assert.Equal(0x40, ReadControl());
    }

    [Fact]
    public void Dropping_Chip_Select_Abandons_A_Transfer()
    {
        WriteCommand(CmdReset);
        Begin(CmdControl);
        for (int i = 0; i < 4; i++) // half of 0xFF
        {
            Pins(Sio | Cs);
            Pins(Sio | Cs | Sck);
        }
        End();

        Assert.Equal(0x00, ReadControl());
    }

    [Fact]
    public void Bytes_Without_The_Fixed_Code_Are_Not_Commands()
    {
        WriteCommand(0x22, 0xFF); // fixed code 0010, not 0110
        Assert.Equal(0x40, ReadControl());
    }

    [Fact]
    public void Peeking_Between_Clocked_Bits_Leaves_The_Read_Alone()
    {
        WriteCommand(CmdReset);
        WriteCommand(CmdControl, 0x40);
        Begin(CmdTime | Read);
        _bus.Write16(Direction, 5, N);
        var bytes = new byte[3];
        for (int b = 0; b < 3; b++)
        {
            int value = 0;
            for (int i = 0; i < 8; i++)
            {
                Pins(Cs);
                _bus.Peek(Data);
                Pins(Cs | Sck);
                _bus.Peek(Data);
                _bus.Peek(Data + 1);
                value = value >> 1 | (_bus.Peek(Data) & Sio) >> 1 << 7;
            }
            bytes[b] = (byte)value;
        }
        End();

        Assert.Equal([0x80 | 0x14, 0x07, 0x09], bytes);
    }

    [Theory]
    [InlineData("AXVE")]
    [InlineData("AXPJ")]
    [InlineData("BPEE")]
    [InlineData("BPRE")] // FireRed and LeafGreen: for ROM hacks that add a clock
    [InlineData("BPGS")]
    public void Ruby_Sapphire_Emerald_FireRed_And_LeafGreen_Have_The_Clock_By_Game_Code(string code) =>
        Assert.True(GbaCartridge.Load(CartridgeTests.Rom(code: code)).HasRtc);

    [Fact]
    public void Other_Games_Have_No_Clock() => Assert.False(GbaCartridge.Load(CartridgeTests.Rom(code: "AACE")).HasRtc);

    [Theory]
    [InlineData(0x400, true)]
    [InlineData(0x402, false)] // not word-aligned
    public void The_Siirtc_Id_String_Marks_A_Clock(int offset, bool expected)
    {
        var rom = CartridgeTests.Rom(code: "AACE");
        "SIIRTC_V001"u8.CopyTo(rom.AsSpan(offset));
        Assert.Equal(expected, GbaCartridge.Load(rom).HasRtc);
    }
}

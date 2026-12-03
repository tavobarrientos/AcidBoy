using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Core.Hardware;

namespace AcidBoy.Tests.Core;

public class Mbc3Tests
{
    private const int DotsPerSecond = 4194304;

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static Mbc3Cartridge Load(int romBanks, byte ramSizeCode = 0x03, byte type = 0x10, TimeProvider? time = null) =>
        (Mbc3Cartridge)Cartridge.Load(TestRoms.Create(type, romBanks, ramSizeCode), time);

    private static void SelectAndEnable(Cartridge cart, byte register)
    {
        cart.Write(0x0000, 0x0A);
        cart.Write(0x4000, register);
    }

    private static void Latch(Cartridge cart)
    {
        cart.Write(0x6000, 0x00);
        cart.Write(0x6000, 0x01);
    }

    private static byte ReadRtc(Cartridge cart, byte register)
    {
        cart.Write(0x4000, register);
        return cart.Read(0xA000);
    }

    [Theory]
    [InlineData(0x0F)]
    [InlineData(0x10)]
    [InlineData(0x11)]
    [InlineData(0x12)]
    [InlineData(0x13)]
    public void Loads_Mbc3_Mapper(byte type) => Assert.IsType<Mbc3Cartridge>(Load(4, 0x03, type));

    [Fact]
    public void Only_Timer_Types_Have_A_Clock()
    {
        Assert.NotNull(Load(4, 0x00, 0x0F).Clock);
        Assert.NotNull(Load(4, 0x03, 0x10).Clock);
        Assert.Null(Load(4, 0x03, 0x13).Clock);
        Assert.True(Load(4, 0x00, 0x0F).HasBattery); // timer + battery with no RAM still saves
    }

    [Theory]
    [InlineData(0x00, 1)]
    [InlineData(0x01, 1)]
    [InlineData(0x45, 0x45)]
    [InlineData(0x7F, 0x7F)]
    [InlineData(0xFF, 0x7F)] // 7-bit register on regular MBC3
    public void Selects_Seven_Bit_Rom_Bank(byte value, int expected)
    {
        var cart = Load(128);
        cart.Write(0x2000, value);
        Assert.Equal(expected, cart.Read(0x4000));
        Assert.Equal(0, cart.Read(0x0000));
    }

    [Fact]
    public void Ram_Banks_Are_Selected_Directly()
    {
        var cart = Load(4);
        cart.Write(0x0000, 0x0A);
        for (byte bank = 0; bank < 4; bank++)
        {
            cart.Write(0x4000, bank);
            cart.Write(0xB000, (byte)(0x20 + bank));
        }
        for (byte bank = 0; bank < 4; bank++)
        {
            cart.Write(0x4000, bank);
            Assert.Equal(0x20 + bank, cart.Read(0xB000));
        }
    }

    [Fact]
    public void Rtc_Reads_Latched_Values_Until_Relatched()
    {
        var cart = Load(4);
        SelectAndEnable(cart, 0x08);
        Latch(cart);
        Assert.Equal(0, ReadRtc(cart, 0x08));

        cart.Tick(DotsPerSecond * 5);
        Assert.Equal(0, ReadRtc(cart, 0x08)); // still latched

        Latch(cart);
        Assert.Equal(5, ReadRtc(cart, 0x08));
    }

    [Fact]
    public void Rtc_Carries_Through_Minutes_Hours_And_Days()
    {
        var cart = Load(4);
        SelectAndEnable(cart, 0x08);
        cart.Write(0xA000, 59);           // seconds
        cart.Write(0x4000, 0x09); cart.Write(0xA000, 59); // minutes
        cart.Write(0x4000, 0x0A); cart.Write(0xA000, 23); // hours
        cart.Write(0x4000, 0x0B); cart.Write(0xA000, 0xFF); // days low

        cart.Tick(DotsPerSecond);
        Latch(cart);
        Assert.Equal(0, ReadRtc(cart, 0x08));
        Assert.Equal(0, ReadRtc(cart, 0x09));
        Assert.Equal(0, ReadRtc(cart, 0x0A));
        Assert.Equal(0, ReadRtc(cart, 0x0B));
        Assert.Equal(0x01, ReadRtc(cart, 0x0C) & 0x01); // day bit 8
    }

    [Fact]
    public void Day_Counter_Overflow_Sets_Sticky_Carry()
    {
        var cart = Load(4);
        var clock = cart.Clock!;
        SelectAndEnable(cart, 0x0B);
        cart.Write(0xA000, 0xFF);
        cart.Write(0x4000, 0x0C); cart.Write(0xA000, 0x01); // day 511

        clock.AdvanceSeconds(86400);
        Assert.Equal(0, clock.Days);
        Assert.True(clock.DayCarry);

        clock.AdvanceSeconds(86400);
        Assert.True(clock.DayCarry); // stays set until the game clears it
    }

    [Fact]
    public void Out_Of_Range_Seconds_Wrap_Without_Carry()
    {
        var cart = Load(4);
        SelectAndEnable(cart, 0x08);
        cart.Write(0xA000, 63);
        cart.Tick(DotsPerSecond);
        Assert.Equal(0, cart.Clock!.Seconds);
        Assert.Equal(0, cart.Clock.Minutes);
    }

    [Fact]
    public void Halt_Stops_The_Clock()
    {
        var cart = Load(4);
        SelectAndEnable(cart, 0x0C);
        cart.Write(0xA000, 0x40);
        cart.Tick(DotsPerSecond * 3);
        Assert.Equal(0, cart.Clock!.Seconds);

        cart.Write(0xA000, 0x00);
        cart.Tick(DotsPerSecond * 3);
        Assert.Equal(3, cart.Clock.Seconds);
    }

    [Fact]
    public void Save_Includes_Rtc_Footer_And_Catches_Up_On_Load()
    {
        var time = new FakeTime(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var cart = Load(4, time: time);
        cart.Write(0x0000, 0x0A);
        cart.Write(0xA000, 0x77);
        cart.Write(0x4000, 0x0A); cart.Write(0xA000, 10); // 10:00:00

        byte[] save = cart.ExportSaveData();
        Assert.Equal(0x8000 + RealTimeClock.SaveFooterLength, save.Length);

        time.Now = time.Now.AddDays(2).AddHours(3).AddMinutes(4).AddSeconds(5);
        var restored = Load(4, time: time);
        restored.ImportSaveData(save);

        restored.Write(0x0000, 0x0A);
        restored.Write(0x4000, 0x00);
        Assert.Equal(0x77, restored.Read(0xA000));

        var clock = restored.Clock!;
        Assert.Equal((2, 13, 4, 5), (clock.Days, clock.Hours, clock.Minutes, clock.Seconds));
    }

    [Fact]
    public void Clock_Advances_With_Emulated_Time_Through_The_Bus()
    {
        var cart = Load(4);
        var gb = new GameBoy(cart, new GameBoyOptions { Model = HardwareModel.Dmg });
        gb.RunDots(DotsPerSecond * 2L + 1000);
        Assert.Equal(2, cart.Clock!.Seconds);
    }
}

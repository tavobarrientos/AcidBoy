using AcidBoy.Core;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class GpioTests
{
    private const Access N = Access.NonSequential;

    /// <summary>A chip that records the pin levels it saw and drives <see cref="Output"/>.</summary>
    private sealed class FakeChip : IGpioChip
    {
        public List<int> Seen { get; } = [];
        public int Output { get; set; }
        public void PinsChanged(int pins) => Seen.Add(pins);
    }

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();

    /// <summary>A ROM whose bytes at 0xC0-0xCF are 0xC0, 0xC1, ... so reads show whether they come from the ROM.</summary>
    private static byte[] Rom()
    {
        var rom = CartridgeTests.Rom();
        for (int i = 0xC0; i < 0xD0; i++) rom[i] = (byte)i;
        return rom;
    }

    private GbaBus Bus(IGpioDevice? gpio)
    {
        _interrupts.Attach(_io);
        return new GbaBus(_scheduler, _io, _interrupts, Rom(), new byte[GbaBus.BiosSize]) { Gpio = gpio };
    }

    [Fact]
    public void Without_A_Port_The_Rom_Reads_Unchanged_And_Ignores_Stores()
    {
        var bus = Bus(null);
        bus.Write16(0x080000C8, 1, N);
        bus.Write16(0x080000C4, 0xF, N);

        Assert.Equal(0xC5C4, bus.Read16(0x080000C4, N));
        Assert.Equal(0xC7C6C5C4u, bus.Read32(0x080000C4, N));
        Assert.Equal(0xCBCAC9C8u, bus.Read32(0x080000C8, N));
        Assert.Equal(0xC9, bus.Read8(0x080000C9, N));
    }

    [Fact]
    public void While_Write_Only_The_Port_Reads_As_Rom()
    {
        var chip = new FakeChip { Output = 0xF };
        var bus = Bus(new Gpio(chip));
        bus.Write16(0x080000C4, 0x5, N);

        Assert.Equal(0xC5C4, bus.Read16(0x080000C4, N));
        Assert.Equal(0xC7C6C5C4u, bus.Read32(0x080000C4, N));
        Assert.Equal(0xC8, bus.Read8(0x080000C8, N));
    }

    [Fact]
    public void Readable_Port_Gives_The_Latch_On_Outputs_And_The_Chip_On_Inputs()
    {
        var chip = new FakeChip { Output = 0b1010 };
        var bus = Bus(new Gpio(chip));
        bus.Write16(0x080000C8, 1, N);
        bus.Write16(0x080000C6, 0b0101, N); // the GBA drives pins 0 and 2
        bus.Write16(0x080000C4, 0b0101, N);

        Assert.Equal(0b1111, bus.Read16(0x080000C4, N));
        Assert.Equal(0b0101, bus.Read16(0x080000C6, N));
        Assert.Equal(1, bus.Read16(0x080000C8, N));
        Assert.Equal(0x000F, bus.Read8(0x080000C4, N));
        Assert.Equal(0, bus.Read8(0x080000C5, N));
        Assert.Equal(0x0005000Fu, bus.Read32(0x080000C4, N));
        Assert.Equal(0xCBCA0001u, bus.Read32(0x080000C8, N)); // 0xCA is ROM again
        Assert.Equal(0xC3C2C1C0u, bus.Read32(0x080000C0, N));
        Assert.Equal(0xCA, bus.Read8(0x080000CA, N));
    }

    [Fact]
    public void The_Data_Latch_Keeps_All_Bits_And_The_Chip_Sees_Direction_Changes()
    {
        var chip = new FakeChip();
        var bus = Bus(new Gpio(chip));
        bus.Write16(0x080000C4, 0b0111, N); // written before the direction, as games do
        bus.Write16(0x080000C6, 0b0111, N);

        Assert.Equal([0b0000, 0b0111], chip.Seen);
    }

    [Fact]
    public void Byte_And_Word_Stores_Reach_The_Port()
    {
        var chip = new FakeChip();
        var bus = Bus(new Gpio(chip));
        bus.Write32(0x080000C4, 0x000F_0005, N); // data 5, then direction F
        Assert.Equal([0b0000, 0b0101], chip.Seen); // the data write sees direction 0
        bus.Write8(0x080000C8, 1, N);
        bus.Write8(0x080000C4, 0x03, N);

        Assert.Equal(0b0011, bus.Read16(0x080000C4, N));
        Assert.Equal(0b1111, bus.Read16(0x080000C6, N));
    }

    [Fact]
    public void Mirrors_Outside_Wait_State_0_Stay_Rom()
    {
        var chip = new FakeChip();
        var bus = Bus(new Gpio(chip));
        bus.Write16(0x080000C8, 1, N);
        bus.Write16(0x0A0000C4, 0xF, N);
        bus.Write16(0x0C0000C6, 0xF, N);

        Assert.Empty(chip.Seen);
        Assert.Equal(0xC5C4, bus.Read16(0x0A0000C4, N));
        Assert.Equal(0xC5C4, bus.Read16(0x0C0000C4, N));
    }

    [Fact]
    public void Peek_Reads_The_Port_Without_Telling_The_Chip()
    {
        var chip = new FakeChip { Output = 0b0010 };
        var bus = Bus(new Gpio(chip));
        bus.Write16(0x080000C8, 1, N);
        int seen = chip.Seen.Count;

        Assert.Equal(0x02, bus.Peek(0x080000C4));
        Assert.Equal(seen, chip.Seen.Count);
    }

    [Fact]
    public void A_Console_Puts_The_Clock_On_The_Port_Only_For_Rtc_Games()
    {
        var plain = new GameBoyAdvance(GbaCartridge.Load(CartridgeTests.Rom()), new EmulatorOptions());
        var rtc = new GameBoyAdvance(GbaCartridge.Load(CartridgeTests.Rom(code: "BPEE")), new EmulatorOptions());

        Assert.Null(plain.Bus.Gpio);
        Assert.IsType<Gpio>(rtc.Bus.Gpio);
    }
}

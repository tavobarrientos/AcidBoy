using System.Buffers.Binary;
using AcidBoy.GBA;
using AcidBoy.GBA.Saves;

namespace AcidBoy.Tests.GBA;

public class SaveBusTests
{
    private const Access N = Access.NonSequential;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();

    private GbaBus Bus(ISaveChip? chip, int romSize = 0x1000)
    {
        _interrupts.Attach(_io);
        return new GbaBus(_scheduler, _io, _interrupts, CartridgeTests.Rom(romSize), new byte[GbaBus.BiosSize]) { SaveChip = chip };
    }

    [Fact]
    public void Sram_Wider_Reads_Repeat_The_Byte_On_Both_Mirrors()
    {
        var bus = Bus(new Sram());
        bus.Write8(0x0E000020, 0x5A, N);

        Assert.Equal(0x5A, bus.Read8(0x0E010020, N));
        Assert.Equal(0x5A, bus.Read8(0x0F000020, N));
        Assert.Equal(0x5A5A, bus.Read16(0x0E000020, N));
        Assert.Equal(0x5A5A5A5Au, bus.Read32(0x0E000020, N));
    }

    [Theory]
    [InlineData(0u, 0xBB)]
    [InlineData(1u, 0xAA)]
    public void A_Halfword_Store_Keeps_The_Byte_Its_Address_Selects(uint offset, byte expected)
    {
        var sram = new Sram();
        var bus = Bus(sram);
        bus.Write16(0x0E000100 + offset, 0xAABB, N);

        Assert.Equal(expected, sram.Peek(0x100 + offset));
        Assert.Equal(0xFF, sram.Peek(0x100 + (offset ^ 1)));
    }

    [Theory]
    [InlineData(0u, 0xDD)]
    [InlineData(1u, 0xCC)]
    [InlineData(2u, 0xBB)]
    [InlineData(3u, 0xAA)]
    public void A_Word_Store_Keeps_The_Byte_Its_Address_Selects(uint offset, byte expected)
    {
        var sram = new Sram();
        var bus = Bus(sram);
        bus.Write32(0x0E000200 + offset, 0xAABBCCDD, N);

        Assert.Equal(expected, sram.Peek(0x200 + offset));
        for (uint i = 0; i < 4; i++)
            if (i != offset) Assert.Equal(0xFF, sram.Peek(0x200 + i));
    }

    [Fact]
    public void A_Word_Store_To_Flash_Is_One_Command_Write()
    {
        var flash = new Flash(1);
        var bus = Bus(flash);
        bus.Write8(0x0E005555, 0xAA, N);
        bus.Write8(0x0E002AAA, 0x55, N);
        bus.Write8(0x0E005555, 0xA0, N);
        bus.Write32(0x0E000010, 0x11223344, N);

        Assert.Equal(0x44, flash.Peek(0x10));
        Assert.Equal(0xFF, flash.Peek(0x12)); // a second byte would need a second command
    }

    [Fact]
    public void Peek_Leaves_The_Chip_Alone()
    {
        var flash = new Flash(2);
        var bus = Bus(flash);
        bus.Write8(0x0E005555, 0xAA, N);
        bus.Write8(0x0E002AAA, 0x55, N);
        bus.Write8(0x0E005555, 0x90, N);

        Assert.Equal(0x62, bus.Peek(0x0E000000));
        Assert.Equal(0x13, bus.Peek(0x0E000001));
        Assert.True(flash.IdMode);
        Assert.Equal(0x62, bus.Read8(0x0E000000, N));
    }

    [Fact]
    public void Without_A_Chip_The_Save_Region_Reads_0xFF_And_Ignores_Writes()
    {
        var bus = Bus(null);
        bus.Write8(0x0E000000, 0x12, N);
        bus.Write16(0x0E000002, 0x1234, N);
        Assert.Equal(0xFF, bus.Read8(0x0E000000, N));
        Assert.Equal(0xFFFF, bus.Read16(0x0E000002, N));
        Assert.Equal(0xFF, bus.Peek(0x0F000000));
    }

    [Fact]
    public void An_Eeprom_Does_Not_Answer_In_The_Sram_Region()
    {
        var bus = Bus(new Eeprom());
        Assert.Equal(0xFF, bus.Read8(0x0E000000, N));
    }

    [Theory]
    [InlineData(0x1000, 0x0D000000u, true)]
    [InlineData(0x1000, 0x0DFFFF00u, true)]
    [InlineData(0x100_0000 + 0x1000, 0x0D000000u, false)]
    [InlineData(0x100_0000 + 0x1000, 0x0DFFFF00u, true)]
    public void The_Eeprom_Takes_All_Of_0x0D_Only_For_Roms_Up_To_16M(int romSize, uint address, bool eeprom)
    {
        var bus = Bus(new Eeprom(), romSize);
        // An idle EEPROM reads 1 (ready); the large ROM's data there is zero.
        ushort expected = eeprom ? (ushort)1 : (ushort)0;
        Assert.Equal(expected, bus.Read16(address, N));
        Assert.Equal(expected & 0xFF, bus.Peek(address));
    }

    // ---- EEPROM over DMA3, as games drive it ----

    private const uint Buffer = 0x02000000;

    private (GbaBus Bus, Dma Dma, Eeprom Eeprom) EepromSystem()
    {
        var eeprom = new Eeprom();
        var bus = Bus(eeprom);
        var dma = new Dma(_scheduler, _io, _interrupts, bus);
        eeprom.DmaCount = () => dma.LatchedCount(3);
        return (bus, dma, eeprom);
    }

    private void Dma3(uint source, uint dest, int count)
    {
        _io.Write16(0xD4, (ushort)source);
        _io.Write16(0xD6, (ushort)(source >> 16));
        _io.Write16(0xD8, (ushort)dest);
        _io.Write16(0xDA, (ushort)(dest >> 16));
        _io.Write16(0xDC, (ushort)count);
        _io.Write16(0xDE, 0x8000); // enable, immediate, halfwords, both addresses increment
        _scheduler.Advance(Dma.StartDelay);
    }

    private static void PutBits(GbaBus bus, uint at, ulong bits, int count)
    {
        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bus.Ewram.AsSpan((int)(at - Buffer) + 2 * i), (ushort)((bits >> (count - 1 - i)) & 1));
    }

    [Theory]
    [InlineData(6, Eeprom.SmallSize)]
    [InlineData(14, Eeprom.LargeSize)]
    public void Dma3_Writes_And_Reads_An_Eeprom_Block(int addressBits, int size)
    {
        var (bus, _, eeprom) = EepromSystem();
        const ulong Data = 0xFEDCBA9876543210;

        // Write request: "10", the address 3, 64 data bits, "0".
        int writeLength = 2 + addressBits + 64 + 1;
        PutBits(bus, Buffer, 0b10, 2);
        PutBits(bus, Buffer + 4, 3, addressBits);
        PutBits(bus, Buffer + 4 + 2 * (uint)addressBits, Data, 64);
        PutBits(bus, Buffer + 4 + 2 * (uint)addressBits + 128, 0, 1);
        Dma3(Buffer, 0x0D000000, writeLength);
        Assert.Equal(addressBits, eeprom.AddressBits);
        Assert.Equal(size, eeprom.Export().Length);
        Assert.Equal(0x76, eeprom.Export()[3 * 8 + 4]);

        // Read request: "11", the address, "0"; then 68 bits back.
        int requestLength = 2 + addressBits + 1;
        PutBits(bus, Buffer, 0b11, 2);
        PutBits(bus, Buffer + 4, 3, addressBits);
        PutBits(bus, Buffer + 4 + 2 * (uint)addressBits, 0, 1);
        Dma3(Buffer, 0x0D000000, requestLength);
        Dma3(0x0D000000, Buffer + 0x400, 68);

        ulong value = 0;
        for (int i = 0; i < 68; i++)
        {
            ushort bit = BinaryPrimitives.ReadUInt16LittleEndian(bus.Ewram.AsSpan(0x400 + 2 * i));
            if (i < 4) Assert.Equal(0, bit);
            else value = value << 1 | bit;
        }
        Assert.Equal(Data, value);
    }
}

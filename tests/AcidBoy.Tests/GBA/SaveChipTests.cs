using AcidBoy.GBA.Saves;

namespace AcidBoy.Tests.GBA;

public class SaveChipTests
{
    private static void Command(Flash flash, byte command)
    {
        flash.Write(0x5555, 0xAA);
        flash.Write(0x2AAA, 0x55);
        flash.Write(0x5555, command);
    }

    private static void Program(Flash flash, uint address, byte value)
    {
        Command(flash, 0xA0);
        flash.Write(address, value);
    }

    [Fact]
    public void Sram_Starts_Erased_Mirrors_Every_32K_And_Marks_Itself_Dirty()
    {
        var sram = new Sram();
        Assert.Equal(0xFF, sram.Read(0x1234));
        Assert.False(sram.Dirty);

        sram.Write(0x0010, 0x42);
        Assert.Equal(0x42, sram.Read(0x8010));
        Assert.True(sram.Dirty);
        Assert.Equal(SaveType.Sram, sram.Type);
    }

    [Fact]
    public void Sram_Exports_And_Imports_Its_32K()
    {
        var sram = new Sram();
        sram.Write(0x7FFF, 0x5A);
        byte[] image = sram.Export();
        Assert.Equal(Sram.Size, image.Length);
        Assert.Equal(0x5A, image[0x7FFF]);

        var other = new Sram();
        other.Import([1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3, 0xFF }, new[] { other.Read(0), other.Read(1), other.Read(2), other.Read(3) });
    }

    [Theory]
    [InlineData(1, 0x32, 0x1B)]
    [InlineData(2, 0x62, 0x13)]
    public void Flash_Id_Mode_Gives_The_Manufacturer_Then_The_Device(int banks, byte manufacturer, byte device)
    {
        var flash = new Flash(banks);
        Command(flash, 0x90);
        Assert.Equal(manufacturer, flash.Read(0));
        Assert.Equal(device, flash.Read(1));
        Assert.Equal(manufacturer, flash.Peek(0x10000)); // the 64K window repeats

        Command(flash, 0xF0);
        Assert.Equal(0xFF, flash.Read(0));
        Assert.False(flash.IdMode);
    }

    [Fact]
    public void A_Lone_F0_Also_Leaves_Id_Mode()
    {
        var flash = new Flash(2);
        Command(flash, 0x90);
        flash.Write(0x5555, 0xF0);
        Assert.False(flash.IdMode);
    }

    [Fact]
    public void Flash_Programs_Only_After_The_A0_Command()
    {
        var flash = new Flash(1);
        flash.Write(0x0100, 0x12);
        Assert.Equal(0xFF, flash.Read(0x0100));
        Assert.False(flash.Dirty);

        Program(flash, 0x0100, 0x12);
        Assert.Equal(0x12, flash.Read(0x0100));
        Assert.True(flash.Dirty);

        flash.Write(0x0101, 0x34); // one byte per command
        Assert.Equal(0xFF, flash.Read(0x0101));
    }

    [Fact]
    public void A_Broken_Command_Sequence_Does_Nothing()
    {
        var flash = new Flash(1);
        flash.Write(0x5555, 0xAA);
        flash.Write(0x2AAB, 0x55);
        flash.Write(0x5555, 0xA0);
        flash.Write(0x0000, 0x00);
        Assert.Equal(0xFF, flash.Read(0));
    }

    [Fact]
    public void Sector_Erase_Clears_Its_4K_And_Chip_Erase_Clears_Everything()
    {
        var flash = new Flash(1);
        Program(flash, 0x1000, 0x00);
        Program(flash, 0x1FFF, 0x00);
        Program(flash, 0x2000, 0x00);

        Command(flash, 0x80);
        flash.Write(0x5555, 0xAA);
        flash.Write(0x2AAA, 0x55);
        flash.Write(0x1234, 0x30);
        Assert.Equal(0xFF, flash.Read(0x1000));
        Assert.Equal(0xFF, flash.Read(0x1FFF));
        Assert.Equal(0x00, flash.Read(0x2000));

        Command(flash, 0x80);
        Command(flash, 0x10);
        Assert.Equal(0xFF, flash.Read(0x2000));
    }

    [Fact]
    public void The_128K_Chip_Switches_Banks_With_B0_And_The_64K_One_Ignores_It()
    {
        var flash = new Flash(2);
        Program(flash, 0x0010, 0x01);
        Command(flash, 0xB0);
        flash.Write(0, 1);
        Assert.Equal(1, flash.Bank);
        Assert.Equal(0xFF, flash.Read(0x0010));
        Program(flash, 0x0010, 0x02);

        Command(flash, 0xB0);
        flash.Write(0, 0);
        Assert.Equal(0x01, flash.Read(0x0010));
        byte[] image = flash.Export();
        Assert.Equal(0x20000, image.Length);
        Assert.Equal(0x02, image[0x10010]);

        var small = new Flash(1);
        Command(small, 0xB0);
        small.Write(0, 1);
        Assert.Equal(0, small.Bank);
        Assert.Equal(0x10000, small.Export().Length);
    }

    [Fact]
    public void Flash_Reset_State_Keeps_The_Data_But_Drops_Commands_And_Bank()
    {
        var flash = new Flash(2);
        Program(flash, 0x0001, 0x33);
        Command(flash, 0xB0);
        flash.Write(0, 1);
        Command(flash, 0x90);

        flash.ResetState();
        Assert.False(flash.IdMode);
        Assert.Equal(0, flash.Bank);
        Assert.Equal(0x33, flash.Read(0x0001));
    }

    // ---- EEPROM ----

    private static void Send(Eeprom eeprom, ulong bits, int count)
    {
        for (int i = count - 1; i >= 0; i--)
            eeprom.Write(0x0D000000, (byte)((bits >> i) & 1));
    }

    private static void WriteBlock(Eeprom eeprom, int addressBits, uint block, ulong value)
    {
        Send(eeprom, 0b10, 2);
        Send(eeprom, block, addressBits);
        Send(eeprom, value, 64);
        Send(eeprom, 0, 1);
    }

    private static ulong ReadBlock(Eeprom eeprom, int addressBits, uint block)
    {
        Send(eeprom, 0b11, 2);
        Send(eeprom, block, addressBits);
        Send(eeprom, 0, 1);
        for (int i = 0; i < 4; i++) Assert.Equal(0, eeprom.Read(0x0D000000));
        ulong value = 0;
        for (int i = 0; i < 64; i++) value = value << 1 | eeprom.Read(0x0D000000);
        return value;
    }

    [Theory]
    [InlineData(73, 9, 6, Eeprom.SmallSize)]
    [InlineData(81, 17, 14, Eeprom.LargeSize)]
    public void Eeprom_Tells_Its_Width_From_The_Dma_Count_And_Round_Trips_A_Block(int writeCount, int readCount, int bits, int size)
    {
        int count = writeCount;
        var eeprom = new Eeprom { DmaCount = () => count };
        WriteBlock(eeprom, bits, 5, 0x0123456789ABCDEF);
        Assert.Equal(bits, eeprom.AddressBits);
        Assert.True(eeprom.Dirty);
        Assert.Equal(1, eeprom.Read(0x0D000000)); // ready at once

        count = readCount;
        Assert.Equal(0x0123456789ABCDEFUL, ReadBlock(eeprom, bits, 5));
        Assert.Equal(1, eeprom.Read(0x0D000000));

        byte[] image = eeprom.Export();
        Assert.Equal(size, image.Length);
        Assert.Equal(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF }, image.AsSpan(40, 8).ToArray());
    }

    [Fact]
    public void Eeprom_Peek_Does_Not_Advance_The_Read()
    {
        var eeprom = new Eeprom { DmaCount = () => 17 };
        eeprom.Import(new byte[] { 0x80 }.Concat(new byte[Eeprom.LargeSize - 1]).ToArray());
        Send(eeprom, 0b11, 2);
        Send(eeprom, 0, 14);
        Send(eeprom, 0, 1);
        for (int i = 0; i < 4; i++) eeprom.Read(0);

        Assert.Equal(1, eeprom.Peek(0));
        Assert.Equal(1, eeprom.Peek(0));
        Assert.Equal(1, eeprom.Read(0));
        Assert.Equal(0, eeprom.Read(0));
    }

    [Fact]
    public void A_512_Byte_Image_Makes_A_Small_Eeprom()
    {
        var eeprom = new Eeprom();
        eeprom.Import(new byte[Eeprom.SmallSize]);
        Assert.Equal(6, eeprom.AddressBits);
        Assert.Equal(Eeprom.SmallSize, eeprom.Export().Length);
    }
}

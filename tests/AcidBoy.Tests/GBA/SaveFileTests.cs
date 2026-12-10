using System.Text;
using AcidBoy.GBA;
using AcidBoy.GBA.Saves;

namespace AcidBoy.Tests.GBA;

/// <summary>The .sav files: the raw chip image, as mGBA, VBA-M and NanoBoyAdvance write it.</summary>
public class SaveFileTests
{
    private static GbaCartridge Cartridge(string id)
    {
        var rom = CartridgeTests.Rom(0x2000);
        Encoding.ASCII.GetBytes(id).CopyTo(rom, 0x1000);
        return GbaCartridge.Load(rom);
    }

    private static byte[] Pattern(int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)(i * 7 + (i >> 8));
        return data;
    }

    [Theory]
    [InlineData("SRAM_V113", Sram.Size)]
    [InlineData("FLASH512_V131", 0x10000)]
    [InlineData("FLASH1M_V103", 0x20000)]
    [InlineData("EEPROM_V124", Eeprom.SmallSize)]
    [InlineData("EEPROM_V124", Eeprom.LargeSize)]
    public void A_Save_File_Round_Trips_At_The_Chips_Size(string id, int size)
    {
        byte[] image = Pattern(size);
        var cartridge = Cartridge(id);
        Assert.True(cartridge.HasBattery);
        cartridge.ImportSaveData(image);
        Assert.False(cartridge.SaveDirty);

        byte[] exported = cartridge.ExportSaveData();
        Assert.Equal(image, exported);

        var again = Cartridge(id);
        again.ImportSaveData(exported);
        Assert.Equal(image, again.ExportSaveData());
    }

    [Theory]
    [InlineData("SRAM_V113", Sram.Size)]
    [InlineData("FLASH_V126", 0x10000)]
    [InlineData("FLASH1M_V103", 0x20000)]
    public void A_Fresh_Chip_Exports_Its_Full_Erased_Size(string id, int size)
    {
        byte[] image = Cartridge(id).ExportSaveData();
        Assert.Equal(size, image.Length);
        Assert.All(image, b => Assert.Equal(0xFF, b));
    }

    [Theory]
    [InlineData("SRAM_V113", Sram.Size)]
    [InlineData("FLASH1M_V103", 0x20000)]
    [InlineData("EEPROM_V124", Eeprom.LargeSize)]
    public void Shorter_Files_Fill_The_Start_And_Longer_Ones_Are_Cut(string id, int size)
    {
        var shorter = Cartridge(id);
        shorter.ImportSaveData([1, 2, 3]);
        byte[] image = shorter.ExportSaveData();
        Assert.Equal(new byte[] { 1, 2, 3, 0xFF }, image.AsSpan(0, 4).ToArray());

        var longer = Cartridge(id);
        byte[] big = Pattern(size + 100);
        longer.ImportSaveData(big);
        Assert.Equal(big.AsSpan(0, size).ToArray(), longer.ExportSaveData());
    }

    [Fact]
    public void An_Export_Is_A_Copy_The_Chip_Does_Not_Change_Afterwards()
    {
        var cartridge = Cartridge("FLASH1M_V103");
        var flash = (Flash)cartridge.SaveChip!;
        byte[] before = cartridge.ExportSaveData();
        flash.Write(0x5555, 0xAA);
        flash.Write(0x2AAA, 0x55);
        flash.Write(0x5555, 0xA0);
        flash.Write(0x0010, 0x12);
        Assert.Equal(0xFF, before[0x10]);
        Assert.Equal(0x12, cartridge.ExportSaveData()[0x10]);
    }

    [Fact]
    public void Erasing_An_Already_Erased_Sector_Does_Not_Mark_The_Save_Dirty()
    {
        var flash = new Flash(1);
        void Command(byte c)
        {
            flash.Write(0x5555, 0xAA);
            flash.Write(0x2AAA, 0x55);
            flash.Write(0x5555, c);
        }

        Command(0x80);
        flash.Write(0x5555, 0xAA);
        flash.Write(0x2AAA, 0x55);
        flash.Write(0x1000, 0x30);
        Assert.False(flash.Dirty);

        Command(0x80);
        Command(0x10); // chip erase of an erased chip
        Assert.False(flash.Dirty);

        Command(0xA0);
        flash.Write(0x1000, 0x00);
        Assert.True(flash.Dirty);
        flash.Dirty = false;
        Command(0x80);
        flash.Write(0x5555, 0xAA);
        flash.Write(0x2AAA, 0x55);
        flash.Write(0x1000, 0x30);
        Assert.True(flash.Dirty);
        Assert.Equal(0xFF, flash.Peek(0x1000));
    }

    private static void Send(Eeprom eeprom, ulong bits, int count)
    {
        for (int i = count - 1; i >= 0; i--) eeprom.Write(0x0D000000, (byte)((bits >> i) & 1));
    }

    private static void WriteBlock(Eeprom eeprom, int addressBits, uint block, ulong value)
    {
        Send(eeprom, 0b10, 2);
        Send(eeprom, block, addressBits);
        Send(eeprom, value, 64);
        Send(eeprom, 0, 1);
    }

    [Fact]
    public void An_Eeprom_Of_Unknown_Size_Never_Written_Exports_Nothing()
    {
        var eeprom = new Eeprom();
        Assert.Equal(0, eeprom.AddressBits);
        Assert.Empty(eeprom.Export());
        Assert.Empty(Cartridge("EEPROM_V124").ExportSaveData());
    }

    [Theory]
    [InlineData(Eeprom.SmallSize, 6)]
    [InlineData(100, 6)]
    [InlineData(Eeprom.LargeSize, 14)]
    [InlineData(Eeprom.SmallSize + 1, 14)]
    public void An_Imported_File_Tells_The_Eeprom_Size_And_Export_Keeps_It(int length, int bits)
    {
        var eeprom = new Eeprom();
        eeprom.Import(Pattern(length));
        Assert.Equal(bits, eeprom.AddressBits);
        Assert.Equal(bits == 6 ? Eeprom.SmallSize : Eeprom.LargeSize, eeprom.Export().Length);
    }

    [Fact]
    public void A_512_Byte_Save_Stays_512_Bytes_After_The_Game_Writes_It()
    {
        var eeprom = new Eeprom { DmaCount = () => 73 };
        eeprom.Import(Pattern(Eeprom.SmallSize));
        WriteBlock(eeprom, 6, 63, 0x1122334455667788);
        Assert.True(eeprom.Dirty);
        byte[] image = eeprom.Export();
        Assert.Equal(Eeprom.SmallSize, image.Length);
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 }, image.AsSpan(504, 8).ToArray());
    }

    [Fact]
    public void The_Games_Dma_Count_Overrides_The_Size_Of_An_Imported_File()
    {
        // An 8 KB file from another emulator for a 512-byte game: the game's 6-bit addresses win.
        var eeprom = new Eeprom { DmaCount = () => 73 };
        eeprom.Import(Pattern(Eeprom.LargeSize));
        Assert.Equal(14, eeprom.AddressBits);
        WriteBlock(eeprom, 6, 1, 0xFFFF_0000_FFFF_0000);
        Assert.Equal(6, eeprom.AddressBits);
        Assert.Equal(Eeprom.SmallSize, eeprom.Export().Length);

        // Once the game told the size, a later import doesn't change it.
        eeprom.Import(Pattern(Eeprom.LargeSize));
        Assert.Equal(6, eeprom.AddressBits);
    }

    [Fact]
    public void An_Eeprom_Written_With_An_Unexplained_Dma_Count_Exports_8K()
    {
        var eeprom = new Eeprom { DmaCount = () => 1 };
        WriteBlock(eeprom, 14, 2, 0x0102030405060708);
        Assert.Equal(0, eeprom.AddressBits);
        Assert.Equal(Eeprom.LargeSize, eeprom.Export().Length);
    }

    [Fact]
    public void Rewriting_An_Eeprom_Block_With_The_Same_Data_Is_Not_A_Change()
    {
        var eeprom = new Eeprom { DmaCount = () => 81 };
        WriteBlock(eeprom, 14, 3, 0xFFFF_FFFF_FFFF_FFFF); // the erased value
        Assert.False(eeprom.Dirty);
        Assert.Equal(Eeprom.LargeSize, eeprom.Export().Length); // the size is known now
        WriteBlock(eeprom, 14, 3, 0xAB);
        Assert.True(eeprom.Dirty);
    }
}

using System.Text;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.GBA.Saves;

namespace AcidBoy.Tests.GBA;

public class CartridgeTests
{
    /// <summary>A ROM of <paramref name="size"/> bytes with a valid header (no Nintendo logo, which nothing checks).</summary>
    internal static byte[] Rom(int size = 0x1000, string title = "ACIDTEST", string code = "AACE")
    {
        var rom = new byte[size];
        Encoding.ASCII.GetBytes(title).CopyTo(rom, 0xA0);
        Encoding.ASCII.GetBytes(code).CopyTo(rom, 0xAC);
        rom[0xB2] = 0x96;
        rom[0xBD] = GbaCartridge.HeaderComplement(rom);
        return rom;
    }

    [Fact]
    public void A_Valid_Header_Is_Recognized_And_Read()
    {
        var cartridge = GbaCartridge.Load(Rom(title: "  HELLO\u0001GBA ", code: "BXYZ"));

        Assert.True(new GbaCore().Recognizes(cartridge.Rom));
        Assert.Equal("HELLOGBA", cartridge.Title);
        Assert.Equal("BXYZ", cartridge.GameCode);
        Assert.Equal(GamePlatform.GameBoyAdvance, cartridge.Platform);
        Assert.Equal(".gba", cartridge.RomExtension);
        Assert.False(cartridge.HasBattery);
    }

    [Fact]
    public void The_Complement_Is_Minus_The_Header_Sum_Minus_0x19()
    {
        var rom = new byte[0xC0];
        rom[0xA0] = 0x10;
        rom[0xB2] = 0x96;

        Assert.Equal(unchecked((byte)(-(0x10 + 0x96) - 0x19)), GbaCartridge.HeaderComplement(rom));
    }

    [Fact]
    public void A_Bad_Fixed_Byte_Or_Complement_Or_Short_Rom_Is_Refused()
    {
        var badFixed = Rom();
        badFixed[0xB2] = 0x00;
        var badComplement = Rom();
        badComplement[0xBD]++;

        Assert.False(GbaCartridge.HasValidHeader(badFixed));
        Assert.False(GbaCartridge.HasValidHeader(badComplement));
        Assert.False(GbaCartridge.HasValidHeader(Rom().AsSpan(0, 0xBF)));
        var error = Assert.Throws<NotSupportedException>(() => GbaCartridge.Load(badComplement));
        Assert.Contains("Not a Game Boy Advance ROM", error.Message);
    }

    [Fact]
    public void A_Rom_Larger_Than_32_MiB_Is_Refused()
    {
        Assert.Throws<NotSupportedException>(() => GbaCartridge.Load(Rom(GbaCartridge.MaxRomSize + 1)));
    }

    [Fact]
    public void A_Game_Boy_Rom_Is_Not_Recognized()
    {
        var gb = TestRoms.Create(0x00, 2);
        Assert.False(new GbaCore().Recognizes(gb));
    }

    private static byte[] RomWithId(string id, int at)
    {
        var rom = Rom(0x2000);
        Encoding.ASCII.GetBytes(id).CopyTo(rom, at);
        return rom;
    }

    [Theory]
    [InlineData("EEPROM_V124", SaveType.Eeprom)]
    [InlineData("SRAM_V113", SaveType.Sram)]
    [InlineData("SRAM_F_V100", SaveType.Sram)]
    [InlineData("FLASH_V126", SaveType.Flash64)]
    [InlineData("FLASH512_V131", SaveType.Flash64)]
    [InlineData("FLASH1M_V103", SaveType.Flash128)]
    [InlineData("FLASH2M_V103", SaveType.None)]
    public void The_Save_Type_Comes_From_The_Id_String(string id, SaveType type)
    {
        var cartridge = GbaCartridge.Load(RomWithId(id, 0x1000));
        Assert.Equal(type, cartridge.SaveType);
        Assert.Equal(type, cartridge.SaveChip?.Type ?? SaveType.None);
    }

    [Fact]
    public void An_Id_String_Off_A_Word_Boundary_Does_Not_Count()
    {
        Assert.Equal(SaveType.None, GbaCartridge.Load(RomWithId("SRAM_V113", 0x1002)).SaveType);
        Assert.Equal(SaveType.None, GbaCartridge.Load(Rom()).SaveType);
    }

    [Fact]
    public void Save_Data_Goes_Through_The_Chip_And_A_Chip_Means_A_Battery()
    {
        var cartridge = GbaCartridge.Load(RomWithId("SRAM_V113", 0x1000));
        Assert.True(cartridge.HasBattery);
        var image = new byte[Sram.Size];
        image[5] = 0x42;
        cartridge.ImportSaveData(image);
        Assert.Equal(0x42, cartridge.SaveChip!.Peek(5));
        Assert.False(cartridge.SaveDirty);

        cartridge.SaveChip.Write(6, 0x43);
        Assert.True(cartridge.SaveDirty);
        Assert.Equal(0x43, cartridge.ExportSaveData()[6]);
        cartridge.SaveDirty = false;
        Assert.False(cartridge.SaveChip.Dirty);
    }

    [Fact]
    public void Without_A_Chip_There_Is_Nothing_To_Save()
    {
        var cartridge = GbaCartridge.Load(Rom());
        Assert.False(cartridge.HasBattery);
        Assert.Empty(cartridge.ExportSaveData());
        cartridge.ImportSaveData([1, 2, 3]);
        cartridge.SaveDirty = true;
        Assert.False(cartridge.SaveDirty);
    }
}

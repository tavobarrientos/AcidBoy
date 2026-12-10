using System.Text;
using AcidBoy.Core;
using AcidBoy.GBA;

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
}

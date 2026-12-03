using AcidBoy.Core.Cartridges;

namespace AcidBoy.Tests.Core;

public class Mbc5Tests
{
    private static Cartridge Load(int romBanks, byte ramSizeCode = 0, byte type = 0x19) =>
        Cartridge.Load(TestRoms.Create(type, romBanks, ramSizeCode));

    [Theory]
    [InlineData(0x19)]
    [InlineData(0x1A)]
    [InlineData(0x1B)]
    [InlineData(0x1C)]
    [InlineData(0x1D)]
    [InlineData(0x1E)]
    public void Loads_Mbc5_Mapper(byte type) => Assert.IsType<Mbc5Cartridge>(Load(4, 0x03, type));

    [Fact]
    public void Bank_0_Is_Selectable_In_Switchable_Area()
    {
        var cart = Load(8);
        Assert.Equal(1, cart.Read(0x4000));
        cart.Write(0x2000, 0x00);
        Assert.Equal(0, cart.Read(0x4000));
    }

    [Fact]
    public void Uses_Nine_Bit_Rom_Bank_Number()
    {
        var cart = Load(512); // 8 MiB
        cart.Write(0x2000, 0x34);
        cart.Write(0x3000, 0x01);
        Assert.Equal(0x34, cart.Read(0x4000)); // bank 0x134: marker byte is the low 8 bits
        Assert.Equal(0x134, ((Mbc5Cartridge)cart).CurrentRomBank);

        cart.Write(0x3000, 0x00);
        Assert.Equal(0x034, ((Mbc5Cartridge)cart).CurrentRomBank);
        Assert.Equal(0, cart.Read(0x0000)); // low area is always bank 0
    }

    [Fact]
    public void Ram_Has_Sixteen_Banks_And_Requires_Exact_Enable_Value()
    {
        var cart = Load(4, ramSizeCode: 0x04); // 128 KiB = 16 banks
        cart.Write(0x0000, 0x1A); // not exactly 0x0A
        cart.Write(0xA000, 0x55);
        Assert.Equal(0xFF, cart.Read(0xA000));

        cart.Write(0x0000, 0x0A);
        for (byte bank = 0; bank < 16; bank++)
        {
            cart.Write(0x4000, bank);
            cart.Write(0xA000, (byte)(0x80 + bank));
        }
        for (byte bank = 0; bank < 16; bank++)
        {
            cart.Write(0x4000, bank);
            Assert.Equal(0x80 + bank, cart.Read(0xA000));
        }
    }

    [Fact]
    public void Rumble_Bit_Drives_Motor_And_Is_Not_A_Ram_Bank_Bit()
    {
        var cart = Load(4, ramSizeCode: 0x03, type: 0x1E); // rumble + 32 KiB RAM
        cart.Write(0x0000, 0x0A);
        cart.Write(0x4000, 0x01);
        cart.Write(0xA000, 0x11);

        cart.Write(0x4000, 0x09); // bank 1 + rumble
        Assert.True(cart.RumbleActive);
        Assert.Equal(0x11, cart.Read(0xA000));

        cart.Write(0x4000, 0x01);
        Assert.False(cart.RumbleActive);
    }

    [Fact]
    public void Non_Rumble_Cart_Never_Reports_Rumble()
    {
        var cart = Load(4, ramSizeCode: 0x04, type: 0x1B);
        cart.Write(0x4000, 0x08);
        Assert.False(cart.RumbleActive);
        Assert.True(cart.HasBattery);
    }
}

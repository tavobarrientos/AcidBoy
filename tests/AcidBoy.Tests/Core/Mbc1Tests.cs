using AcidBoy.Core.Cartridges;

namespace AcidBoy.Tests.Core;

public class Mbc1Tests
{
    private static Cartridge Load(int romBanks, byte ramSizeCode = 0, byte type = 0x01) =>
        Cartridge.Load(TestRoms.Create(type, romBanks, ramSizeCode));

    [Fact]
    public void Loads_Mbc1_Mapper_For_Mbc1_Types()
    {
        Assert.IsType<Mbc1Cartridge>(Load(4, type: 0x01));
        Assert.IsType<Mbc1Cartridge>(Load(4, 0x02, type: 0x02));
        Assert.IsType<Mbc1Cartridge>(Load(4, 0x02, type: 0x03));
        Assert.IsType<RomOnlyCartridge>(Load(2, type: 0x00));
    }

    [Fact]
    public void Unsupported_Mapper_Throws()
    {
        var rom = TestRoms.Create(0x05, 4); // MBC2
        Assert.Throws<NotSupportedException>(() => Cartridge.Load(rom));
    }

    [Fact]
    public void Defaults_To_Bank_1_In_Switchable_Area()
    {
        var cart = Load(8);
        Assert.Equal(0, cart.Read(0x0000));
        Assert.Equal(1, cart.Read(0x4000));
    }

    [Theory]
    [InlineData(0x00, 1)] // bank 0 is translated to 1
    [InlineData(0x01, 1)]
    [InlineData(0x05, 5)]
    [InlineData(0x1F, 31)]
    public void Selects_Rom_Bank_With_Bank1_Register(byte value, int expectedBank)
    {
        var cart = Load(32);
        cart.Write(0x2000, value);
        Assert.Equal(expectedBank, cart.Read(0x4000));
    }

    [Fact]
    public void Bank_Number_Is_Masked_To_Rom_Size_After_Zero_Check()
    {
        var cart = Load(16); // 256 KiB
        cart.Write(0x2000, 0x12);
        Assert.Equal(2, cart.Read(0x4000));

        // 0x10 is non-zero for the 5-bit register, so it is not bumped to 1; masking then yields bank 0.
        cart.Write(0x2000, 0x10);
        Assert.Equal(0, cart.Read(0x4000));
    }

    [Fact]
    public void Bank2_Supplies_Upper_Rom_Bits_On_Large_Roms()
    {
        var cart = Load(128); // 2 MiB
        cart.Write(0x2000, 0x00);
        cart.Write(0x4000, 0x01);
        Assert.Equal(0x21, cart.Read(0x4000)); // 0x20 is unreachable, becomes 0x21

        cart.Write(0x2000, 0x05);
        cart.Write(0x4000, 0x03);
        Assert.Equal(0x65, cart.Read(0x4000));

        // Mode 0: the low area always shows bank 0.
        Assert.Equal(0x00, cart.Read(0x0000));

        // Mode 1: the low area follows BANK2.
        cart.Write(0x6000, 0x01);
        Assert.Equal(0x60, cart.Read(0x0000));
    }

    [Fact]
    public void Ram_Is_Disabled_Until_Enabled()
    {
        var cart = Load(4, ramSizeCode: 0x02);
        cart.Write(0xA000, 0x42);
        Assert.Equal(0xFF, cart.Read(0xA000));

        cart.Write(0x0000, 0x0A);
        cart.Write(0xA000, 0x42);
        Assert.Equal(0x42, cart.Read(0xA000));

        cart.Write(0x0000, 0x00);
        Assert.Equal(0xFF, cart.Read(0xA000));

        cart.Write(0x0000, 0xFA); // only the low nibble matters
        Assert.Equal(0x42, cart.Read(0xA000));
    }

    [Fact]
    public void Ram_Banking_Requires_Mode_1()
    {
        var cart = Load(4, ramSizeCode: 0x03); // 32 KiB = 4 banks
        cart.Write(0x0000, 0x0A);

        cart.Write(0x6000, 0x01);
        for (byte bank = 0; bank < 4; bank++)
        {
            cart.Write(0x4000, bank);
            cart.Write(0xA123, (byte)(0x10 + bank));
        }
        for (byte bank = 0; bank < 4; bank++)
        {
            cart.Write(0x4000, bank);
            Assert.Equal(0x10 + bank, cart.Read(0xA123));
        }

        // Mode 0 always maps RAM bank 0.
        cart.Write(0x6000, 0x00);
        cart.Write(0x4000, 0x03);
        Assert.Equal(0x10, cart.Read(0xA123));
    }

    [Fact]
    public void Battery_Ram_Round_Trips_Through_Export_And_Import()
    {
        var cart = Load(4, ramSizeCode: 0x02, type: 0x03);
        Assert.True(cart.HasBattery);

        cart.Write(0x0000, 0x0A);
        cart.Write(0xA010, 0x99);
        Assert.True(cart.RamDirty);

        byte[] saved = cart.ExportSaveData();
        var other = Load(4, ramSizeCode: 0x02, type: 0x03);
        other.ImportSaveData(saved);
        other.Write(0x0000, 0x0A);
        Assert.Equal(0x99, other.Read(0xA010));
        Assert.False(other.RamDirty);
    }

    [Fact]
    public void Mbc1_Without_Battery_Does_Not_Persist()
    {
        Assert.False(Load(4, ramSizeCode: 0x02, type: 0x02).HasBattery);
        Assert.False(Load(4, type: 0x01).HasBattery);
    }
}
